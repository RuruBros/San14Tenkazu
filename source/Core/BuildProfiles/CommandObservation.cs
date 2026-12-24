namespace San14Tenkazu;

// Check a second snapshot independently of the native return value. The
// observations never authorize a call, undo an effect or certify a reload.
internal static class CommandObservation
{
    internal sealed record Grant(int baseId, int force, int ruler);
    internal sealed record Move(int Id, string transfer, int target);
    internal sealed record Demo(int force);

    internal static bool Confirm(GameCommand command, object target, GameSnapshot before, GameSnapshot after, bool cameraAtTarget)
    {
        if (before.Session is not { IsPlaying: true, Entries.Length: >= 3 } first ||
            after.Session is not { IsPlaying: true, Entries.Length: >= 3 } last ||
            first.Entries[2].Address == 0 || first.Entries[2].Address != last.Entries[2].Address ||
            before.Date is null || after.Date is null || before.Hour is < 0 or > 23 || before.Hour != after.Hour ||
            command != GameCommand.Calendar && before.Date != after.Date ||
            (command == GameCommand.Demo ? after.ActivePlayer is null : !before.SamePlayerAs(after)))
            return false;

        return (command, target) switch
        {
            (GameCommand.Camera, int tile) => tile is >= 0 and < GameMemory.TileCount && cameraAtTarget,
            (GameCommand.Calendar, GameCalendarDate d) => d.IsValid && after.Date != before.Date && after.Date == (d.Year, d.Month, d.Day),
            (GameCommand.Demo, Demo d) => before.IsDemoPlay && !after.IsDemoPlay && after.PlayerForce == d.force,
            (GameCommand.GiveBase, Grant grant) => BaseGrants.Owner(before, grant.baseId) == 0 &&
                BaseGrants.Owner(after, grant.baseId) == grant.force && BaseGrants.Ruler(after, grant.force)?.Id == grant.ruler,
            (GameCommand.OwnedItems, RecordEdit[] edits) => edits is [{ Kind: RecordKind.Item }] && FieldsMatch(before, after, edits),
            (GameCommand.Alliance, RecordEdit[] edits) => edits.Length > 0 && edits.All(e => e.Kind == RecordKind.Force &&
                e.Changes.All(c => ForceFields.IsAgreement(c.Field))) && FieldsMatch(before, after, edits),
            (GameCommand.Independence, CityIndependence.Request request) => CityIndependence.Confirmed(before, after, request),
            (GameCommand.Surrender, ForceSurrenders.Request request) => SurrenderConfirmed(request, before, after),
            (GameCommand.Captivity, OfficerCaptivity.Request request) =>
                before.OfficerById.TryGetValue(request.Officer, out var free) && free.Status is >= 2 and <= 5 &&
                after.OfficerById.TryGetValue(request.Officer, out var prisoner) && prisoner.Address == free.Address && prisoner.Status == 6 &&
                prisoner[OfficerFields.Office] == OfficerFields.NoOffice && prisoner[OfficerFields.Captivity] == 0 &&
                OfficerCaptivity.Targets(before).Any(t => t.Force == request.Force && t.Base == prisoner.BaseId) &&
                OfficerCaptivity.BaseForce(after, prisoner.BaseId) == request.Force &&
                OfficerCaptivity.Targets(after).Any(t => t.Force == request.Force) &&
                CapturePostsReleased(before, after, free),
            (GameCommand.Revival, OfficerRevival.Request request) =>
                OfficerRevival.Plan(before, request) is { Refused: false } plan && FieldsMatch(before, after, plan.Edits),
            (GameCommand.Transfer, Move move) => TransferConfirmed(move, before, after),
            _ => false
        };
    }

    // TryBuildLayout replaces an unreadable table with zeroes, and the snapshot
    // skips unreadable slots. Neither case proves that a force holds no gates.
    internal static bool CompleteGates(ulong[]? slots, GameSnapshot data)
    {
        const int count = GameMemory.GateLast - GameMemory.GateFirst + 1;
        if (slots is not { Length: count } || data.Gates.Length != count) return false;
        for (int i = 0; i < count; i++)
        {
            var gate = data.Gates[i];
            if (slots[i] == 0 || slots[i] != gate.Address || gate.Id != GameMemory.GateFirst + i ||
                data.GateOwner(gate) is null) return false;
        }
        return true;
    }

    // SnapshotReader skips unreadable districts. A partial table cannot prove
    // the absence of a surviving command, even when every city was transferred.
    internal static bool CompleteSurrenderWorld(GameLayout layout, GameSnapshot state) =>
        CompleteGates(layout.Gates, state) && CompleteCorps(layout.Corps, state) &&
        state.CityIds.All(id => state.CityOwner(id) is not null);

    internal static bool CompleteCorps(ulong[]? slots, GameSnapshot state)
    {
        if (slots is not { Length: GameBuildFacts.Memory.ForceCount }) return false;
        for (int id = 1; id < slots.Length; id++)
            if (slots[id] == 0 || !state.CorpsRecords.TryGetValue(id, out var c) ||
                c.Id != id || c.Address != slots[id] || c.Force != state.ForceOfCorps(id)) return false;
        return true;
    }

    private static bool Disbanded(int force, GameSnapshot before, GameSnapshot after)
    {
        // Use the native CorpsValid fields even when the leader row is stale.
        // A missing leader row must not make a surviving district disappear.
        if (after.CorpsRecords.Values.Any(c => c.Id > 0 && c.Force == force && c.Number != 0 && c.Leader != 0) ||
            after.Officers.Any(o => OfficerFields.IsMember(o.Status) && after.ForceOfCorps(o.Corps) == force))
            return false;
        foreach (var previous in before.CorpsRecords.Values.Where(c => c.Force == force))
            if (after.CorpsRecords.GetValueOrDefault(previous.Id)?.Address != previous.Address) return false;
        foreach (var previous in before.OfficersOf(force))
        {
            if (!after.OfficerById.TryGetValue(previous.Id, out var current) || current.Address != previous.Address ||
                OfficerFields.IsMember(current.Status) && after.ServingForce(current) is null) return false;
        }
        return true;
    }

    private static bool SurrenderConfirmed(ForceSurrenders.Request request, GameSnapshot before, GameSnapshot after)
    {
        if (before.ActivePlayer != request.Player || request.From == before.PlayerForce || request.From == request.To ||
            request.From is < 1 or > GameMemory.MaxPlayerForce || request.To is < 1 or > GameMemory.MaxPlayerForce ||
            BaseGrants.Ruler(before, request.From)?.Id != request.FromRuler ||
            BaseGrants.Ruler(before, request.To)?.Id != request.ToRuler ||
            !before.ForceRecords.TryGetValue(request.From, out var old) || old.Ruler != request.FromRuler ||
            !before.ForceRecords.TryGetValue(request.To, out var recipient) || recipient.Ruler != request.ToRuler ||
            !after.ForceRecords.TryGetValue(request.From, out var from) || from.Ruler is not (0 or 0xFFFF) ||
            BaseGrants.Ruler(after, request.From) is not null || after.CitiesOf(request.From).Any() ||
            !after.ForceRecords.TryGetValue(request.To, out var to) || to.Ruler != request.ToRuler ||
            BaseGrants.Ruler(after, request.To)?.Id != request.ToRuler || !Disbanded(request.From, before, after)) return false;

        // Do not infer ownership from a gate's possibly stale corps. Only
        // certify observed transfers, including the county centres of gates.
        if (after.Gates.Length != before.Gates.Length || after.GatesOf(request.From).Any()) return false;
        foreach (var gate in before.Gates)
        {
            if (before.GateOwner(gate) is not int oldOwner ||
                after.Gates.FirstOrDefault(g => g.Id == gate.Id) is not { } current ||
                after.GateOwner(current) is not int owner ||
                oldOwner == request.From && owner != request.To) return false;
        }
        bool transferred = false;
        if (!before.CityIds.SequenceEqual(after.CityIds)) return false;
        foreach (int id in before.CityIds)
        {
            if (before.CityOwner(id) is not int oldOwner || after.CityOwner(id) is not int owner) return false;
            if (oldOwner != request.From) continue;
            if (owner != request.To) return false;
            transferred = true;
        }
        return transferred;
    }

    private static bool FieldsMatch(GameSnapshot before, GameSnapshot after, IReadOnlyList<RecordEdit> edits) =>
        edits.Count != 0 && edits.All(e => e.Changes.Count > 0 && after.DataAt(e.Kind, e.Address) is { } bytes &&
            e.Changes.All(c => c.Field.Read(bytes) == c.Value)) &&
        edits.Any(e => before.DataAt(e.Kind, e.Address) is { } bytes && e.Changes.Any(c => c.Field.Read(bytes) != c.Value));

    private static bool TransferConfirmed(Move move, GameSnapshot before, GameSnapshot after)
    {
        if (!Enum.TryParse<Transfer>(move.transfer, out var kind) || !Enum.IsDefined(kind) ||
            !before.OfficerById.TryGetValue(move.Id, out var officer) || !after.OfficerById.TryGetValue(move.Id, out var current))
            return false;
        var plan = Transfers.Plan(before, officer, kind, move.target);
        if (plan.Refused || current.Address != officer.Address || current.BaseId != move.target ||
            after.ServingForce(current) is not int force || force != BaseGrants.Owner(before, move.target) ||
            force != BaseGrants.Owner(after, move.target) ||
            officer.Status == 2 && !SuccessionConfirmed(before, after, officer)) return false;
        // The game selects the corps on transfer. Its owning force and all
        // other planned officer fields must still agree.
        var own = plan.Edits.SingleOrDefault(e => e.Kind == RecordKind.Officer && e.Address == officer.Address);
        return own is not null && own.Changes.Count > 0 && own.Changes.All(c =>
            c.Field == OfficerFields.CorpsField || c.Field.Read(current.Data) == c.Value);
    }

    // OfficerCapture.RemoveAppointments and RemoveForcePosts clear these slots.
    // A prisoner's original corps byte can survive and is not an appointment.
    private static bool CapturePostsReleased(GameSnapshot before, GameSnapshot after, OfficerRecord officer)
    {
        int id = officer.Id;
        if (officer.Status != 5 && before.ServingForce(officer) is null ||
            after.CorpsRecords.Values.Any(c => c.Leader == id) ||
            officer.Status == 2 && !SuccessionConfirmed(before, after, officer)) return false;

        bool CityPost(CityRecord c) => c.Governor == id || BitConverter.ToUInt16(c.Data, 0xCA) == id ||
            BitConverter.ToUInt16(c.Data, 0xCC) == id;
        bool CountyPost(CountyRecord c) => BitConverter.ToUInt16(c.Data, 0x36) == id;
        bool ForcePost(ForceRecord f)
        {
            if (f[ForceFields.Strategist] == id) return true;
            for (int field = 0; field < ForceFields.PolicyFields.Length; field++)
                for (int slot = 0; slot < ForceFields.PolicySlots; slot++)
                    if (f[ForceFields.PolicyOfficer(field, slot)] == id) return true;
            return false;
        }

        // A missing row is not proof of release. Verify all previously held
        // posts, including appointments outside the officer's home base.
        return !after.Cities.Any(CityPost) && !after.Gates.Any(g => g.Governor == id) &&
            !after.Counties.Any(CountyPost) && !after.ForceRecords.Values.Any(ForcePost) &&
            before.Cities.Where(CityPost).All(c => after.Cities.Any(r => r.CityId == c.CityId && r.Address == c.Address)) &&
            before.Gates.Where(g => g.Governor == id).All(g => after.Gates.Any(r => r.Id == g.Id && r.Address == g.Address)) &&
            before.Counties.Where(CountyPost).All(c => after.County(c.Index)?.Address == c.Address) &&
            before.ForceRecords.Values.Where(ForcePost).All(f => after.ForceRecords.GetValueOrDefault(f.Id)?.Address == f.Address);
    }

    private static bool SuccessionConfirmed(GameSnapshot before, GameSnapshot after, OfficerRecord officer)
    {
        if (before.ActiveCorps(officer.Corps) is not { } previous || previous.Leader != officer.Id ||
            !after.CorpsRecords.TryGetValue(officer.Corps, out var corps) || corps.Address != previous.Address ||
            corps.Leader == officer.Id || after.CorpsRecords.Values.Any(c => c.Leader == officer.Id)) return false;
        if (before.IsCity(officer.BaseId) && (!after.IsCity(officer.BaseId) ||
            after.Cities[officer.BaseId].Governor == officer.Id)) return false;
        if (!before.IsCity(officer.BaseId) && (after.Gates.FirstOrDefault(g => g.Id == officer.BaseId) is not { } gate ||
            gate[CityFields.GateGovernor] == officer.Id)) return false;
        // A merged district may disappear as an active district. Its former
        // leader must still have been released, even if no successor was needed.
        if (corps.Leader is 0 or 0xFFFF)
            return !after.CityIds.Any(c => after.Cities[c].Corps == corps.Id) &&
                !after.Officers.Any(o => o.Corps == corps.Id && o.Status is >= 1 and <= 4);
        return after.ActiveCorps(officer.Corps)?.Force == previous.Force;
    }
}

namespace San14Tenkazu;

// Only these single-target operations can be selected. Rebuild the plan from
// the live snapshot after confirmation instead of accepting edits from the UI.
internal sealed record ReloadTarget(AdvancedTrial Kind, int Source, int Destination = 0)
{
    internal GameCommand Command => AdvancedTrialPolicy.ReloadCommand(Kind)
        ?? throw new InvalidOperationException(L.Compatibility.Unavailable);

    internal static IEnumerable<int> Sources(GameSnapshot data, AdvancedTrial kind)
    {
        if (!AdvancedTrialPolicy.PlayerEligible(data, kind)) return [];
        var forces = BaseGrants.Takers(data).Select(t => t.Force);
        return kind switch
        {
            AdvancedTrial.OwnedItems => data.Items.Where(i => i.State == ItemFields.Hidden && i.Owner == 0).Select(i => i.Index),
            AdvancedTrial.Alliance => forces.Where(f => data.ForceRecords.TryGetValue(f, out var r) && ForceFields.CanAlly(r)),
            AdvancedTrial.GiveBase => data.CityIds.Where(c => data.CityOwner(c) == 0),
            AdvancedTrial.Captivity => data.Officers.Where(o => o.Status == 5 ||
                o.Status is >= 2 and <= 4 && data.ServingForce(o) is not null).Select(o => o.Id),
            AdvancedTrial.Transfer => data.Officers.Where(o => o.Status == 2 && data.ServingForce(o) is not null &&
                o.BaseId > 0 && Transfers.RequiresNative(data, o, Transfer.Move) &&
                !data.Units.Any(u => u.Commander == o.Id) && Transfers.Blocker(data, o, Transfer.Move).Length == 0).Select(o => o.Id),
            AdvancedTrial.Revival => data.Officers.Where(o => (o.Status is 7 or 9) && !OfficerRevival.IsGenerated(o)).Select(o => o.Id),
            AdvancedTrial.Independence => data.CityIds.Where(c => CityIndependence.Refusal(data, c) is null &&
                CityIndependence.Prepare(data, c).RequestedSlot == 0),
            AdvancedTrial.Surrender => forces.Where(f => f != data.PlayerForce && data.CitiesOf(f).Any()),
            AdvancedTrial.Demo when data.IsDemoPlay => forces,
            _ => []
        };
    }

    internal IEnumerable<int> Destinations(GameSnapshot data) => Kind switch
    {
        AdvancedTrial.OwnedItems => data.Officers.Where(o => o.Id > 0 && o.Status is >= 1 and <= 4).Select(o => o.Id),
        AdvancedTrial.Alliance => Sources(data, Kind).Where(f => f != Source &&
            (data.ForceRecords[Source][ForceFields.Agreement(f)] & 0x7f) == 0 &&
            (data.ForceRecords[f][ForceFields.Agreement(Source)] & 0x7f) == 0),
        AdvancedTrial.GiveBase => BaseGrants.Takers(data).Where(t => BaseGrants.Refusal(data, Source, t.Force) is null).Select(t => t.Force),
        AdvancedTrial.Captivity => OfficerCaptivity.Targets(data).Where(t =>
            t.Force != data.ServingForce(data.OfficerById[Source])).Select(t => t.Force),
        AdvancedTrial.Transfer => Transfers.Targets(data).Where(t => t.Force == data.ServingForce(data.OfficerById[Source]))
            .SelectMany(t => t.Bases).Where(b => b.Base != data.OfficerById[Source].BaseId).Select(b => b.Base),
        AdvancedTrial.Revival => OfficerRevival.Targets(data, RevivalMode.Free).Select(t => t.Base),
        AdvancedTrial.Surrender => BaseGrants.Takers(data).Where(t => t.Force != Source).Select(t => t.Force),
        AdvancedTrial.Independence or AdvancedTrial.Demo => [0],
        _ => []
    };

    // Choose a witness for read-only eligibility checks. Never retain it or
    // use it as input for dispatch. The user still selects the actual target.
    internal static (ReloadTarget Target, object Request)? FirstPlan(GameSnapshot data, AdvancedTrial kind, CancellationToken token)
    {
        foreach (int source in Sources(data, kind))
        {
            token.ThrowIfCancellationRequested();
            var candidate = new ReloadTarget(kind, source);
            foreach (int destination in candidate.Destinations(data))
            {
                token.ThrowIfCancellationRequested();
                var target = candidate with { Destination = destination };
                try { return (target, target.Prepare(data)); }
                catch (InvalidOperationException) { /* The planner can reject a particular officer or destination. */ }
            }
        }
        return null;
    }

    internal object Prepare(GameSnapshot data)
    {
        if (!Sources(data, Kind).Contains(Source) || !Destinations(data).Contains(Destination))
            throw new InvalidOperationException(L.Errors.StateMoved);
        static RecordEdit[] Require(EditPlan plan)
        {
            if (plan.Refused) throw new InvalidOperationException(plan.Refusal);
            return plan.Edits.ToArray();
        }
        switch (Kind)
        {
            case AdvancedTrial.OwnedItems:
                var item = Require(OfficerEdits.Plan(data, Destination, new([], null, null, [Source])));
                if (item is not [{ Kind: RecordKind.Item, Changes.Count: > 0 }]) break;
                return item;
            case AdvancedTrial.Alliance:
                var pair = Require(ForceEdits.Plan(data, Source, [], [], [(Destination, 1)]));
                if (pair.Length != 2 || pair.Any(e => e.Kind != RecordKind.Force || e.Changes.Count != 1 ||
                    !ForceFields.IsAgreement(e.Changes[0].Field))) break;
                return pair;
            case AdvancedTrial.GiveBase:
                return new CommandObservation.Grant(Source, Destination, BaseGrants.Ruler(data, Destination)!.Id);
            case AdvancedTrial.Captivity:
                var capture = new OfficerCaptivity.Request(Source, Destination);
                Require(OfficerCaptivity.Plan(data, capture));
                return capture;
            case AdvancedTrial.Transfer:
                if (Require(Transfers.Plan(data, data.OfficerById[Source], Transfer.Move, Destination)).Length == 0) break;
                return new CommandObservation.Move(Source, Transfer.Move.ToString(), Destination);
            case AdvancedTrial.Revival:
                var revival = new OfficerRevival.Request(Source, RevivalMode.Free, Destination, data.Date!.Value.Year + 1);
                if (Require(OfficerRevival.Plan(data, revival)).Length == 0) break;
                return revival;
            case AdvancedTrial.Independence:
                return CityIndependence.Prepare(data, Source);
            case AdvancedTrial.Surrender:
                return ForceSurrenders.Prepare(data, [Source], Destination).Single();
            case AdvancedTrial.Demo:
                return new CommandObservation.Demo(Source);
        }
        throw new InvalidOperationException(L.Compatibility.Unavailable);
    }
}

using System.Security.Cryptography;
using System.Text.Json;

namespace San14Tenkazu;

// Compare stable record keys across loads. Storage and play pointers are
// checked separately within each pair of samples and are never a load receipt.
internal sealed record CommandWorld(string Digest, int Year, int Month, int Day, int Hour, int Player, bool Demo)
{
    internal static ulong Play(GameSnapshot state) =>
        state.Session is { IsPlaying: true, Entries.Length: >= 3 } session ? session.Entries[2].Address : 0;

    internal static CommandWorld Capture(GameSnapshot state, GameCatalog catalog)
    {
        if (Play(state) == 0 || state.Date is not { } d || !new GameCalendarDate(d.Year, d.Month, d.Day).IsValid ||
            state.Hour is < 0 or > 23 || state.PlayerForce < 0 || state.Cities.Length == 0 || state.Officers.Length == 0 ||
            state.ForceRecords.Count == 0 || state.TileOwners.Length != GameMemory.TileCount || state.TileCounties.Length != state.TileOwners.Length)
            throw new InvalidDataException(L.Errors.StateMoved);
        var image = new
        {
            d.Year, d.Month, d.Day, state.Hour, state.PlayerForce, state.DemoFlag, state.RuntimeRules,
            state.OriginalAbilityTableVerified, catalog,
            cities = state.Cities.Where(r => r.CityId > 0).OrderBy(r => r.CityId).Select(r => new { r.CityId, r.Data }),
            tribes = state.Tribes.OrderBy(r => r.CityId).Select(r => new { r.CityId, r.Data }),
            counties = state.Counties.OrderBy(r => r.Index).Select(r => new { r.Index, r.Data }),
            gates = state.Gates.OrderBy(r => r.Id).Select(r => new { r.Id, r.Data, building = r.Building?.Data }),
            castles = state.CastleByCity.OrderBy(r => r.Key).Select(r => new { r.Key, r.Value.Index, r.Value.Data }),
            facilities = state.Facilities.OrderBy(r => r.Index).ThenBy(r => r.Tile)
                .Select(r => new { r.Index, r.Tile, r.Kind, r.Force, r.Durability, r.Built, building = r.Building?.Data }),
            forces = state.ForceRecords.OrderBy(r => r.Key).Select(r => new { r.Key, r.Value.Data }),
            names = state.Forces.OrderBy(r => r.Key).Select(r => r.Value),
            corps = state.CorpsRecords.OrderBy(r => r.Key).Select(r => new { r.Key, r.Value.Data }),
            officers = state.Officers.OrderBy(r => r.Id).Select(r => new { r.Id, r.Slot, r.Data }),
            units = state.Units.OrderBy(r => r.Slot).Select(r => new { r.Slot, r.County, r.Data }),
            items = state.Items.OrderBy(r => r.Index).Select(r => new { r.Index, r.Data }),
            personalities = state.Personalities.OrderBy(r => r.Index).Select(r => new { r.Index, r.Data }),
            state.TileOwners, state.TileCounties, state.Terrain, state.CorpsForce, state.CorpsLeaders,
            landmarks = state.Landmarks.OrderBy(r => r.Id).Select(r => new { r.Id, r.Tile }),
            caps = state.MilitaryCaps?.Data, play = state.Play?.Data, dlc = state.DlcOfficers?.Order()
        };
        string digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(image)));
        return new(digest, d.Year, d.Month, d.Day, state.Hour, state.PlayerForce, state.IsDemoPlay);
    }
}

internal enum ReloadPhase { AwaitingTitle, AwaitingLoad, Loaded, Confirmed, Failed }

// This is a one-way observation state machine. The permit issuer separately
// checks the command's own concrete result and re-reads its code and world.
internal sealed class CommandRecovery(GameIdentity process, ulong original, CommandWorld before)
{
    internal ReloadPhase Phase { get; private set; } = ReloadPhase.AwaitingTitle;
    internal ulong LoadedWorld { get; private set; }

    internal void Observe(GameIdentity game, GameSessionObservation session)
    {
        if (Phase is ReloadPhase.Failed or ReloadPhase.Confirmed) return;
        if (original == 0 || process != game ||
            session.Error is not null && session is not { Phase: GameSessionPhase.Transition, Error: "Active state stack changed during read" } ||
            session.Phase is GameSessionPhase.Unknown or GameSessionPhase.Unsupported)
        { Phase = ReloadPhase.Failed; return; }
        if (session.Phase is GameSessionPhase.Transition or GameSessionPhase.Starting)
        {
            if (Phase == ReloadPhase.Loaded) Phase = ReloadPhase.Failed;
            return;
        }
        if (session.Phase is not (GameSessionPhase.Playing or GameSessionPhase.Title) ||
            session.Stack == 0 || session.Entries.Length < 3 || session.Entries[2].Address == 0 ||
            game.SessionLayout is not { } schema ||
            GameSessionReader.Classify(session.Entries, session.Pending, schema) != session.Phase)
        { Phase = ReloadPhase.Failed; return; }
        if (session.Phase == GameSessionPhase.Title)
        {
            Phase = Phase == ReloadPhase.Loaded ? ReloadPhase.Failed : ReloadPhase.AwaitingLoad;
            return;
        }
        ulong play = session.Entries[2].Address;
        if (Phase == ReloadPhase.AwaitingTitle)
        {
            if (play != original) Phase = ReloadPhase.Failed;
            return;
        }
        if (LoadedWorld != 0 && play != LoadedWorld) { Phase = ReloadPhase.Failed; return; }
        LoadedWorld = play;
        Phase = ReloadPhase.Loaded;
    }

    internal bool ConfirmedFor(GameIdentity game) =>
        Phase == ReloadPhase.Confirmed && process == game && LoadedWorld != 0;

    internal bool Confirm(GameIdentity game, ulong play, CommandWorld first, CommandWorld second)
    {
        if (Phase != ReloadPhase.Loaded || game != process || play == 0 || LoadedWorld != play ||
            first != before || second != before)
        {
            Phase = ReloadPhase.Failed;
            return false;
        }
        Phase = ReloadPhase.Confirmed;
        return true;
    }
}

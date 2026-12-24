using San14Tenkazu.EnvironmentRules;
using San14Tenkazu.Seasons;

namespace San14Tenkazu;

// Both controllers validate native replies before publishing On. Keep their
// generations separate and require recovery of the very same sessions.
internal sealed record RenderObservation(ulong Season, ulong Environment, ulong Applied, ulong Frames)
{
    internal static RenderObservation? Capture(SeasonStatus? season, EnvironmentStatus? weather, SeasonDate date)
    {
        const EnvironmentEffects visuals = EnvironmentEffects.RainVisual | EnvironmentEffects.SnowVisual;
        if (season is not { Phase: SeasonPhase.On, Scope: SeasonScope.Full, OriginalRestored: false, Requested: true,
                Generation: > 0, Error: null } || season.Date != date ||
            weather is not { Phase: EnvironmentPhase.On, Requested: visuals, Actual: visuals, Restored: false,
                Error: null, Receipt: { } reply } || reply.Error != 0 || reply.Magic != EnvironmentProtocol.Magic ||
            reply.Version != EnvironmentProtocol.Version || reply.Size != System.Runtime.InteropServices.Marshal.SizeOf<EnvironmentProtocol.Reply>() ||
            reply.Generation == 0 || reply.Frames == 0 || reply.Applied == 0 || reply.Applied > reply.Sequence || reply.Flags != (uint)visuals)
            return null;
        return new(season.Generation, reply.Generation, reply.Applied, reply.Frames);
    }

    internal bool Continues(RenderObservation? next) => next is not null && Season == next.Season &&
        Environment == next.Environment && Applied == next.Applied && next.Frames >= Frames;

    internal bool SeasonRecovered(SeasonStatus? state) =>
        state is { Phase: SeasonPhase.Off, OriginalRestored: true, Requested: false } && state.Generation == Season;

    internal bool EnvironmentRecovered(EnvironmentStatus? state, ulong recovered) =>
        state is { Phase: EnvironmentPhase.Off, Restored: true, Actual: EnvironmentEffects.None } && recovered == Environment;
}

using San14Tenkazu.EnvironmentRules;
using San14Tenkazu.Seasons;

namespace San14Tenkazu;

internal static class VisualEvidence
{
    internal static EnvironmentEffects Effect(AdvancedTrial kind) => kind switch
    {
        AdvancedTrial.Season => EnvironmentEffects.None,
        AdvancedTrial.Rain => EnvironmentEffects.RainVisual,
        AdvancedTrial.Snow => EnvironmentEffects.SnowVisual,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    internal static bool Restored(AdvancedTrial kind, RenderObservation? applied, SeasonStatus? renderer,
        EnvironmentStatus? weather, ulong generation) =>
        applied is { Season: > 0 } && applied.SeasonRecovered(renderer) && renderer!.Error is null &&
        (kind == AdvancedTrial.Season
            ? weather is null && generation == 0 && applied.Environment == 0
            : kind is AdvancedTrial.Rain or AdvancedTrial.Snow && applied.Environment != 0 &&
              weather is { Requested: EnvironmentEffects.None, Error: null } && applied.EnvironmentRecovered(weather, generation));

    internal static RenderObservation? Capture(AdvancedTrial kind, SeasonStatus? season, EnvironmentStatus? weather,
        SeasonDate date, EnvironmentValues values)
    {
        bool full = kind == AdvancedTrial.Season;
        if (season is not { Phase: SeasonPhase.On, OriginalRestored: false, Requested: true, Generation: > 0, Error: null } ||
            season.Date != date || season.Scope != (full ? SeasonScope.Full : SeasonScope.Weather)) return null;
        if (full) return weather is null ? new(season.Generation, 0, 0, 0) : null;
        var flag = Effect(kind);
        if (weather is not { Phase: EnvironmentPhase.On, Restored: false, Error: null, Receipt: { } reply } ||
            weather.Requested != flag || weather.Actual != flag || reply.Flags != (uint)flag || reply.Values != values ||
            reply.Error != 0 || reply.Magic != EnvironmentProtocol.Magic || reply.Version != EnvironmentProtocol.Version ||
            reply.Size != System.Runtime.InteropServices.Marshal.SizeOf<EnvironmentProtocol.Reply>() ||
            reply.Generation == 0 || reply.Frames == 0 || reply.Applied == 0 || reply.Applied > reply.Sequence ||
            reply.LastEvent != 0 || reply.Slowed != 0 || reply.TestId != 0 || reply.NoticesQueued != 0 ||
            EnvironmentProtocol.Date(reply.Date) != new GameCalendarDate(date.Year, date.Month, date.Day) ||
            reply.Weather is not { Length: EnvironmentProtocol.CitySlots }) return null;
        for (int i = 0; i < reply.Weather.Length; ++i)
        {
            ulong bit = 1UL << i;
            if (!EnvironmentPolicy.EffectCity(i + 1) || (reply.AvailableCities & bit) == 0 || (reply.UnavailableCities & bit) != 0) continue;
            if (kind == AdvancedTrial.Rain ? reply.Weather[i] is 1 or 2 : reply.Weather[i] is 4 or 8)
                return new(season.Generation, reply.Generation, reply.Applied, reply.Frames);
        }
        return null;
    }

    // Baselines on both sides of the effect reject moving views, overlays,
    // dark/empty captures and unrelated animation in the same pixel.
    internal sealed record Metrics(int Samples, int Stable, int Changed, int Regions, int Residual, bool Passed);

    internal static bool BaselineReady(IReadOnlyList<byte[]> frames)
    {
        if (frames.Count != 3 || frames.Any(f => f.Length != Width * Height * 3)) return false;
        int moving = 0;
        for (int i = 0; i < frames[0].Length; ++i)
            if (Math.Abs(frames[0][i] - frames[1][i]) > 4 || Math.Abs(frames[0][i] - frames[2][i]) > 4) ++moving;
        return moving * 20 <= frames[0].Length && frames.All(HasContrast);
    }

    private static bool HasContrast(byte[] frame)
    {
        int dark = 0, bright = 0;
        int mean = (int)(frame.Sum(v => (int)v) / (double)frame.Length);
        for (int i = 0; i < frame.Length; i += 3)
        {
            int value = (frame[i] + frame[i + 1] + frame[i + 2]) / 3;
            if (value < mean - 20) ++dark;
            if (value > mean + 20) ++bright;
        }
        return Math.Min(dark, bright) >= Width * Height / 100;
    }

    internal static Metrics Compare(AdvancedTrial kind, byte[][] frames)
    {
        if (!AdvancedTrialPolicy.IsVisual(kind) || frames.Length != 9 ||
            frames.Any(f => f.Length != Width * Height * 3)) throw new InvalidDataException("Incomplete client samples");
        int stable = 0, changed = 0, residual = 0, samples = Width * Height;
        int[] regions = new int[12];
        int low = 255, high = 0;
        int Delta(int a, int b, int i) => Math.Max(Math.Abs(frames[a][i] - frames[b][i]),
            Math.Max(Math.Abs(frames[a][i + 1] - frames[b][i + 1]), Math.Abs(frames[a][i + 2] - frames[b][i + 2])));
        for (int pixel = 0; pixel < samples; ++pixel)
        {
            int i = pixel * 3;
            int level = (frames[0][i] + frames[0][i + 1] + frames[0][i + 2]) / 3;
            low = Math.Min(low, level);
            high = Math.Max(high, level);
            if (Delta(0, 1, i) > 4 || Delta(0, 2, i) > 4 || Delta(6, 7, i) > 4 || Delta(6, 8, i) > 4) continue;
            if (Delta(0, 6, i) > 6 || Delta(0, 7, i) > 6 || Delta(0, 8, i) > 6) { residual++; continue; }
            stable++;
            bool seasonal = kind == AdvancedTrial.Season;
            bool signal = seasonal
                ? Delta(0, 3, i) >= 18 && Delta(0, 4, i) >= 18 && Delta(0, 5, i) >= 18 &&
                    Delta(3, 4, i) <= 6 && Delta(3, 5, i) <= 6
                : Math.Max(Delta(3, 4, i), Delta(4, 5, i)) >= 18 &&
                    Math.Max(Delta(0, 3, i), Math.Max(Delta(0, 4, i), Delta(0, 5, i))) >= 18;
            if (!signal) continue;
            changed++;
            regions[(pixel / Width * 3 / Height) * 4 + pixel % Width * 4 / Width]++;
        }
        int spread = regions.Count(n => n >= 12);
        bool passed = frames.All(HasContrast) && high - low >= 50 && stable * 100 >= samples * 95 && residual * 1000 <= samples &&
            changed >= Math.Max(samples / 200, 8 * residual) && changed * 2 < samples && spread >= 4;
        return new(samples, stable, changed, spread, residual, passed);
    }

    internal const int Width = 192, Height = 108;
}

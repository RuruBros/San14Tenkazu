namespace San14Tenkazu;

internal static class RoundTripChecks
{
    internal static GameCalendarDate Neighbor(GameCalendarDate date) =>
        date with { Day = date.Day == 30 ? 29 : date.Day + 1 };

    // This transaction runs within one freeze. Do not call a logger, wait for
    // a frame or give up ownership of the date between the two writes.
    internal static GameClock Clock(IRecordMemory memory, ulong slot, ulong state, ulong worldClass, GameClock expected)
    {
        ulong start = state + CalendarEdits.DateOffset - 8;
        var original = memory.Read(start, 21);
        if (original.Length != 21 || GameClock.Read(original.AsSpan(8, 5)) != expected)
            throw new InvalidDataException(L.Calendar.Stale);
        var target = Neighbor(expected.Date);
        var applied = CalendarEdits.Apply(memory, slot, state, worldClass, expected, target);
        try
        {
            var active = original.ToArray();
            target.Encode().CopyTo(active, 8);
            if (applied != new GameClock(target, expected.Hour) || !memory.Read(start, 21).SequenceEqual(active))
                throw new InvalidDataException(L.Calendar.WriteFailed);
        }
        finally
        {
            // Apply rolls back a failed write to its own input. If the undo
            // failed and the trial still owns the exact temporary clock, retry
            // restoration once. A failed verification never earns a permit.
            try { CalendarEdits.Apply(memory, slot, state, worldClass, applied, expected.Date); }
            catch
            {
                if (CalendarEdits.Read(memory, slot, state, worldClass) == applied)
                    CalendarEdits.Apply(memory, slot, state, worldClass, applied, expected.Date);
                throw;
            }
            if (CalendarEdits.Read(memory, slot, state, worldClass) != expected ||
                !memory.Read(start, 21).SequenceEqual(original))
                throw new InvalidDataException(L.Calendar.RollbackFailed);
        }
        return applied;
    }

    internal readonly record struct Camera(double X, double Height, double Z, double BaseX, double BaseZ)
    {
        private const double Epsilon = 0.001;
        internal bool Finite => double.IsFinite(X) && double.IsFinite(Z) && double.IsFinite(Height) &&
            double.IsFinite(BaseX) && double.IsFinite(BaseZ);
        internal (double X, double Z) Center(int tile) =>
            (BaseX + 702d * (tile % GameMemory.MapColumns),
             BaseZ + Math.Sqrt(3) * 468 * (tile / GameMemory.MapColumns + (tile % 2 == 0 ? 0.5 : 0)));

        internal bool At(int tile)
        {
            if (!Finite || tile is < 0 or >= GameMemory.TileCount) return false;
            var point = Center(tile);
            return Math.Abs(point.X - X) <= Epsilon && Math.Abs(point.Z - Z) <= Epsilon;
        }

        internal bool Same(Camera other) => Finite && other.Finite && BaseX == other.BaseX && BaseZ == other.BaseZ &&
            Math.Abs(Height - other.Height) <= Epsilon && Math.Abs(X - other.X) <= Epsilon && Math.Abs(Z - other.Z) <= Epsilon;

        internal (int Origin, int Destination) Route()
        {
            int origin = -1;
            for (int i = 0; i < GameMemory.TileCount; ++i)
            {
                if (!At(i)) continue;
                if (origin >= 0) throw new InvalidDataException(L.Errors.StateMoved);
                origin = i;
            }
            if (origin < 0) throw new InvalidDataException(L.Calls.WhyNoCamera);
            int neighbor = origin + GameMemory.MapColumns;
            return (origin, neighbor < GameMemory.TileCount ? neighbor : origin - GameMemory.MapColumns);
        }
    }
}

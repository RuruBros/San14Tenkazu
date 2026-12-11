using System.Buffers;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace San14Tenkazu.Tests;

public class SnapshotReadBufferTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private sealed class TrackingPool : ArrayPool<byte>
    {
        internal List<byte[]> Rented { get; } = [];
        internal List<byte[]> Returned { get; } = [];

        public override byte[] Rent(int minimumLength)
        {
            var data = new byte[minimumLength + 64];
            Array.Fill(data, (byte)0xCC);
            Rented.Add(data);
            return data;
        }

        public override void Return(byte[] array, bool clearArray = false)
        {
            Assert.DoesNotContain(array, Returned);
            Returned.Add(array);
            Array.Fill(array, (byte)0xEE);
        }
    }

    [Fact]
    public void ReadsOnlyTheRequestedRangeAndReturnsTheBufferOnce()
    {
        var pool = new TrackingPool();
        IntPtr source = Marshal.AllocHGlobal(256);
        using Process process = Process.GetCurrentProcess();
        try
        {
            Marshal.Copy(Enumerable.Repeat((byte)0x23, 256).ToArray(), 0, source, 256);
            using var buffers = new GameMemory.SnapshotReadBuffers(pool);
            byte[] data = buffers.Read(process.Handle, (ulong)source.ToInt64(), 48);
            Assert.All(data.Take(48), value => Assert.Equal((byte)0x23, value));
            Assert.All(data.Skip(48), value => Assert.Equal((byte)0xCC, value));
            buffers.Dispose();
            Assert.Single(pool.Returned);
            Assert.Same(data, pool.Returned[0]);
        }
        finally { Marshal.FreeHGlobal(source); }
    }

    [Fact]
    public void AFailedReadReturnsBothTheCompletedAndFailedReadBuffers()
    {
        var pool = new TrackingPool();
        IntPtr source = Marshal.AllocHGlobal(256);
        using Process process = Process.GetCurrentProcess();
        try
        {
            Assert.Throws<Win32Exception>(() =>
            {
                using var buffers = new GameMemory.SnapshotReadBuffers(pool);
                buffers.Read(process.Handle, (ulong)source.ToInt64(), 48);
                buffers.Read(process.Handle, 0, 48);
            });
            Assert.Equal(2, pool.Rented.Count);
            Assert.Equal(pool.Rented, pool.Returned);
        }
        finally { Marshal.FreeHGlobal(source); }
    }

    [Fact]
    public void TileFieldsOwnTheirDataAfterTheReadBufferIsReturned()
    {
        var pool = new TrackingPool();
        byte[] tiles = pool.Rent(GameMemory.TileCount * GameMemory.TileStride);
        Array.Clear(tiles);
        SetTile(tiles, 0, 4, 300);
        SetTile(tiles, GameMemory.TileCount - 1, 9, 501);
        var map = GameMemory.ReadTileMap(tiles.AsSpan(0, GameMemory.TileCount * GameMemory.TileStride), null, null);
        pool.Return(tiles);
        Assert.Equal((byte)4, map.Owners[0]);
        Assert.Equal((ushort)300, map.Counties[0]);
        Assert.Equal((byte)9, map.Owners[^1]);
        Assert.Equal((ushort)501, map.Counties[^1]);
    }

    [Fact]
    public void UnchangedTileFieldsDoNotAllocateNewSnapshotArrays()
    {
        var tiles = new byte[GameMemory.TileCount * GameMemory.TileStride];
        SetTile(tiles, 0, 4, 300);
        SetTile(tiles, GameMemory.TileCount - 1, 9, 501);
        var before = GameMemory.ReadTileMap(tiles, null, null);
        var after = GameMemory.ReadTileMap(tiles, before.Owners, before.Counties);
        Assert.Same(before.Owners, after.Owners);
        Assert.Same(before.Counties, after.Counties);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ChangedFieldsCopyBeforeWritingAndKeepTheEarlierSnapshot(bool changeOwner, bool changeCounty)
    {
        var tiles = new byte[GameMemory.TileCount * GameMemory.TileStride];
        SetTile(tiles, 0, 4, 300);
        SetTile(tiles, GameMemory.TileCount - 1, 9, 501);
        var before = GameMemory.ReadTileMap(tiles, null, null);
        SetTile(tiles, 0, changeOwner ? (byte)5 : (byte)4, changeCounty ? (ushort)301 : (ushort)300);
        SetTile(tiles, GameMemory.TileCount - 1, changeOwner ? (byte)10 : (byte)9, changeCounty ? (ushort)502 : (ushort)501);
        var after = GameMemory.ReadTileMap(tiles, before.Owners, before.Counties);
        Assert.Equal((byte)4, before.Owners[0]);
        Assert.Equal((ushort)300, before.Counties[0]);
        Assert.Equal((byte)9, before.Owners[^1]);
        Assert.Equal((ushort)501, before.Counties[^1]);
        Assert.Equal(changeOwner ? (byte)5 : (byte)4, after.Owners[0]);
        Assert.Equal(changeCounty ? (ushort)301 : (ushort)300, after.Counties[0]);
        Assert.Equal(changeOwner ? (byte)10 : (byte)9, after.Owners[^1]);
        Assert.Equal(changeCounty ? (ushort)502 : (ushort)501, after.Counties[^1]);
        Assert.Equal(!changeOwner, ReferenceEquals(before.Owners, after.Owners));
        Assert.Equal(!changeCounty, ReferenceEquals(before.Counties, after.Counties));
    }

    private static void SetTile(byte[] tiles, int tile, byte owner, ushort county)
    {
        tiles[tile * GameMemory.TileStride + 0x14] = owner;
        BinaryPrimitives.WriteUInt16LittleEndian(tiles.AsSpan(tile * GameMemory.TileStride + 0x12), county);
    }

    // All addresses below point into this test process. Returning a TrackingPool buffer
    // immediately overwrites it, so an escaped reference would corrupt a retained record.
    private sealed class LocalTables : IDisposable
    {
        private readonly List<GCHandle> pins = [];
        private readonly Process process = Process.GetCurrentProcess();
        internal GameLayout Layout { get; } = new(new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0),
            0, 0, 0, 0, 0, 0, 0, 0, new ulong[52], new ulong[52], 0, 0, 0);

        internal ulong Pin(byte[] data)
        {
            var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            pins.Add(pin);
            return (ulong)pin.AddrOfPinnedObject().ToInt64();
        }

        internal GameMemory.SnapshotReader Reader(GameLayout layout, GameMemory.SnapshotReadBuffers buffers)
            => new(process.Handle, new(process.Id, default, 0, "offline", false, TestGame.Classes), layout, buffers);

        public void Dispose()
        {
            foreach (var pin in pins) pin.Free();
            process.Dispose();
        }
    }

    private static (GameLayout Layout, GameSnapshot Sample) SnapshotTables(LocalTables memory)
    {
        var sample = new TestGame().Force(1, 7, 1).MilitaryPoints(1, 1, 1, 7, 200)
            .Officer(7, "조조", 1, 1, 1).Officer(8, "", 1, 1, 3).Leading(7)
            .Castle(1, 0, 5).Gate(52, 1).Facility(2, 3, 6, 1, 100)
            .Item(1, "아이템", 0).Item(2, "명품", 7).Build();
        var facility = sample.Facilities[0].Building!.Data;
        var destroyed = (byte[])facility.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(destroyed.AsSpan(GameMemory.BuildingDurabilityOffset), 0);
        var officer = sample.Officers[0].Data;
        var gate = sample.Gates[0];
        var unit = sample.Units[0].Data;
        var emptyUnit = (byte[])unit.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(emptyUnit.AsSpan(UnitFields.CommanderOffset), 0);
        var tiles = new byte[GameMemory.TileCount * GameMemory.TileStride];
        BinaryPrimitives.WriteUInt64LittleEndian(tiles, TestGame.Classes.Tile);
        SetTile(tiles, 0, 1, 300);
        tiles[0x10] = 7;
        tiles[5 * GameMemory.TileStride + GameBuildFacts.Memory.TileBaseOffset] = 1;
        tiles[gate.Tile * GameMemory.TileStride + GameBuildFacts.Memory.TileBaseOffset] = 52;
        tiles[GameBuildFacts.Memory.TileLandmarkOffset] = 100;
        var layout = memory.Layout with
        {
            CityArray = memory.Pin(sample.Cities.SelectMany(c => c.Data).ToArray()),
            CountyArray = memory.Pin(sample.Counties[0].Data), CountyCount = 1,
            OfficerArray = memory.Pin([.. new byte[GameMemory.OfficerStride], .. officer, .. sample.Officers[1].Data, .. officer]), OfficerCount = 4,
            TileArray = memory.Pin(tiles),
            BuildingArray = memory.Pin([.. sample.CastleByCity[1].Data, .. gate.Building!.Data, .. facility, .. destroyed]), BuildingCount = 4,
            Gates = [memory.Pin(gate.Data)],
            UnitArray = memory.Pin([.. emptyUnit, .. unit]), UnitCount = 2,
            ItemArray = memory.Pin([.. new byte[GameMemory.ItemStride], .. sample.Items[0].Data, .. sample.Items[1].Data]), ItemCount = 3
        };
        layout.Forces[1] = memory.Pin(sample.ForceRecords[1].Data);
        layout.Corps[1] = memory.Pin(sample.CorpsRecords[1].Data);
        return (layout, sample);
    }

    [Fact]
    public void SnapshotFiltersSlotsAndRetainsIndependentRowsAfterReturningAllBuffers()
    {
        using var memory = new LocalTables();
        var (layout, sample) = SnapshotTables(memory);
        var pool = new TrackingPool();
        using var buffers = new GameMemory.SnapshotReadBuffers(pool);
        var reader = memory.Reader(layout, buffers);
        var cities = reader.Cities();
        var counties = reader.Counties(cities.Length);
        var officers = reader.Officers();
        var tileData = reader.Tiles();
        var map = GameMemory.ReadTileMap(tileData, null, null);
        var buildings = reader.Buildings(tileData);
        var landmarks = GameMemory.SnapshotReader.Landmarks(tileData);
        var gates = reader.Gates(buildings.Gates);
        var units = reader.Units(tileData, map.Counties);
        var forces = reader.Forces();
        var items = reader.Items();
        buffers.Dispose();
        Assert.Equal(7, pool.Returned.Count);
        Assert.Equal(sample.Cities[1].Data, cities[1].Data);
        Assert.Equal(sample.Counties[0].Data, Assert.Single(counties).Data);
        Assert.Equal([1, 3], officers.Rows.Select(row => row.Slot));
        Assert.Same(officers.Rows[0], officers.ById[7]);
        Assert.Equal("조조", officers.ById[7].Name);
        Assert.Equal(layout.OfficerArray + 3 * GameMemory.OfficerStride, officers.Rows[1].Address);
        Assert.Equal(5, buildings.Castles[1].Tile);
        Assert.Equal(sample.Gates[0].Tile, Assert.Single(gates).Tile);
        Assert.Equal(100, Assert.Single(buildings.Facilities).Durability);
        Assert.Equal((100, 0), Assert.Single(landmarks));
        Assert.Equal((1, 7, 300), (Assert.Single(units).Slot, units[0].Commander, units[0].County));
        Assert.Equal(new UnitTerrainState(0, 7, 0), units[0].Terrain);
        Assert.Equal(7, forces.Forces[1].RulerId);
        Assert.Equal(7, forces.CorpsLeaders[1]);
        Assert.Equal("명품", Assert.Single(items).Name);
    }

    [Fact]
    public void EmptySlotsStillRequireValidClassesButDoNotAllocatePerRow()
    {
        using var memory = new LocalTables();
        const int count = GameBuildFacts.Memory.UnitSlots;
        var bytes = new byte[count * GameMemory.UnitStride];
        for (int i = 0; i < count; i++)
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(i * GameMemory.UnitStride), TestGame.Classes.Unit);
        var layout = memory.Layout with { UnitCount = count, UnitArray = memory.Pin(bytes) };
        var pool = ArrayPool<byte>.Create(bytes.Length, 1);
        using (var warmup = new GameMemory.SnapshotReadBuffers(pool))
            Assert.Empty(memory.Reader(layout, warmup).Units([], []));
        using var buffers = new GameMemory.SnapshotReadBuffers(pool);
        var reader = memory.Reader(layout, buffers);
        long start = GC.GetAllocatedBytesForCurrentThread();
        var rows = reader.Units([], []);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        output.WriteLine($"{count} unused unit slots, {bytes.Length} input bytes, {allocated} managed bytes allocated after warm-up.");
        Assert.Empty(rows);
        Assert.InRange(allocated, 0, 8192);
        bytes[^GameMemory.UnitStride] ^= 1;
        Assert.Throws<InvalidOperationException>(() => reader.Units([], []));
    }
}

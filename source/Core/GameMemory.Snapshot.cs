using System.Buffers.Binary;

namespace San14Tenkazu;

internal static partial class GameMemory
{
    // The caller owns the process handle and the pooled buffers for one snapshot. Validate even
    // unused slots, but only copy rows that are going to outlive the borrowed table.
    internal sealed class SnapshotReader(IntPtr handle, GameIdentity identity, GameLayout layout, SnapshotReadBuffers buffers)
    {
        internal GameSnapshot Read(GameSnapshot? before, GameSessionObservation? session)
        {
            var cities = Cities();
            var counties = Counties(cities.Length);
            var (officers, officerById) = Officers();
            var tiles = Tiles();
            var (owners, tileCounties) = ReadTileMap(tiles, before?.TileOwners, before?.TileCounties);
            byte[] terrainTypes = ReadTerrainMap(tiles, before?.Terrain);
            var (castles, gateBuildings, facilities) = Buildings(tiles);
            var landmarks = Landmarks(tiles);
            var gates = Gates(gateBuildings);
            var units = Units(tiles, tileCounties);
            var militaryCaps = MilitaryCaps();
            var (forces, forceRecords, corpsRecords, corpsForce, corpsLeaders) = Forces();
            var items = Items();
            var personalities = ReadPersonalities(handle, identity, layout);
            PlayRecord? play = ReadPlayRecord(handle, identity);
            IReadOnlySet<int>? dlcOfficers = identity.Verified ? ReadDlcOfficers(handle, identity) : null;
            var (playerForce, demoFlag, date, hour) = State();
            var (rules, originalAbilityTable) = ReadSettings();
            return new GameSnapshot
            {
                Session = VerifySession(session),
                OriginalAbilityTableVerified = originalAbilityTable,
                RuntimeRules = rules,
                Cities = cities,
                Counties = counties,
                Officers = officers,
                CastleByCity = castles,
                TileOwners = owners,
                TileCounties = tileCounties,
                Terrain = terrainTypes,
                Forces = forces,
                ForceRecords = forceRecords,
                CorpsRecords = corpsRecords,
                MilitaryCaps = militaryCaps,
                CorpsForce = corpsForce,
                CorpsLeaders = corpsLeaders,
                OfficerById = officerById,
                Units = units,
                PlayerForce = playerForce,
                DemoFlag = demoFlag,
                Date = date,
                Hour = hour,
                Pace = before is not { Date: not null, Hour: >= 0 } || date is null || hour < 0 ? GamePace.Unknown
                    : before.Date == date && before.Hour == hour ? GamePace.Paused : GamePace.Running,
                Tribes = cities.Where(c => c.CityId > 0 && c.IsTribe).ToArray(),
                Gates = gates,
                Landmarks = landmarks,
                Facilities = facilities,
                Items = items,
                Personalities = personalities.ToArray(),
                Play = play,
                DlcOfficers = dlcOfficers
            };
        }

        private (RuntimeRuleSettings? Rules, bool OriginalAbilityTable) ReadSettings()
        {
            var readOnly = identity.DataProfile;
            var runtimeProfile = RuntimeRuleBuildProfile.Find(identity);
            RuntimeRuleSettings? rules = null;
            if (RuntimeRuleBuildProfile.Supports(identity))
            {
                try { rules = RuntimeRulePatches.DetectFull((address, size) => ReadBytes(handle, address, size), identity.ModuleBase, runtimeProfile); }
                catch (System.ComponentModel.Win32Exception) { /* No runtime evidence. The session is rechecked below. */ }
            }
            else if (!identity.Verified && readOnly is null) rules = RuntimeRuleSettings.Original;
            var abilityTable = readOnly?.AbilityTable ?? CompatibilityReview.Reference(identity)?.AbilityTable;
        bool originalAbilityTable = abilityTable is { } table &&
                ReadOriginalAbilityTable((address, size) => ReadBytes(handle, address, size), identity.ModuleBase, table, runtimeProfile, rules);
            return (rules, originalAbilityTable);
        }

        private GameSessionObservation? VerifySession(GameSessionObservation? session)
        {
            if (session is null) return null;
            var after = RequirePlayingSession(identity);
            if (session.Entries[2].Address != after.Entries[2].Address)
                throw new GameSessionUnavailableException(after with { Phase = GameSessionPhase.Transition, Error = "Game session changed during snapshot read" });
            if (identity.DataProfile is { } profile) RequireSnapshotRoot(handle, identity, layout, profile, after);
            return after;
        }

        private readonly ref struct Table(ReadOnlySpan<byte> bytes, ulong address, int stride, ulong vtable, string kind)
        {
            private readonly ReadOnlySpan<byte> data = bytes;
            internal ulong Address(int slot) => address + (ulong)(slot * stride);

            internal ReadOnlySpan<byte> this[int slot]
            {
                get
                {
                    var row = data.Slice(slot * stride, stride);
                    RequireVtable(row, vtable, kind);
                    return row;
                }
            }
        }

        private Table ReadTable(ulong address, int count, int stride, ulong vtable, string kind)
        {
            int length = checked(count * stride);
            byte[] bytes = length == 0 ? [] : buffers.Read(handle, address, length);
            return new(bytes.AsSpan(0, length), address, stride, vtable, kind);
        }

        internal CityRecord[] Cities()
        {
            int count = (layout.Tribes ? TribeLast : CityCount) + 1;
            byte[] bytes = buffers.Read(handle, layout.CityArray, count * CityStride);
            var cities = new CityRecord[count];
            for (int id = 0; id < count; id++)
            {
                byte[] data = bytes.AsSpan(id * CityStride, CityStride).ToArray();
                ValidateCity(data, identity.Classes.City, id);
                cities[id] = new CityRecord(id, layout.CityArray + (ulong)(id * CityStride), data);
            }
            return cities;
        }

        internal CountyRecord[] Counties(int citySlots)
        {
            var table = ReadTable(layout.CountyArray, layout.CountyCount, CountyStride, identity.Classes.County, L.Terms.RecordCounty);
            var counties = new List<CountyRecord>();
            for (int index = 0; index < layout.CountyCount; index++)
            {
                var row = table[index];
                int home = row[CountyFields.HomeCityOffset];
                if (home > 0 && home < citySlots) counties.Add(new(index, table.Address(index), row.ToArray()));
            }
            return counties.ToArray();
        }

        internal (OfficerRecord[] Rows, Dictionary<int, OfficerRecord> ById) Officers()
        {
            var table = ReadTable(layout.OfficerArray, layout.OfficerCount, OfficerStride, identity.Classes.Officer, L.Terms.RecordOfficer);
            var officers = new List<OfficerRecord>();
            var byId = new Dictionary<int, OfficerRecord>();
            for (int slot = 1; slot < layout.OfficerCount; slot++)
            {
                var row = table[slot];
                int id = BinaryPrimitives.ReadUInt16LittleEndian(row[OfficerFields.IdOffset..]);
                if (id == 0 || NameSpan(row, OfficerFields.SurnameOffset, 7).IsEmpty && NameSpan(row, OfficerFields.GivenNameOffset, 7).IsEmpty)
                    continue;
                var officer = new OfficerRecord(slot, table.Address(slot), row.ToArray());
                officers.Add(officer);
                byId.TryAdd(id, officer); // Duplicate IDs keep separate rows, with the first slot used for lookup.
            }
            return (officers.ToArray(), byId);
        }

        internal ReadOnlySpan<byte> Tiles()
        {
            const int length = TileCount * TileStride;
            var tiles = buffers.Read(handle, layout.TileArray, length).AsSpan(0, length);
            RequireVtable(tiles, identity.Classes.Tile, L.Terms.RecordMap);
            return tiles;
        }

        internal (Dictionary<int, BuildingRecord> Castles, Dictionary<int, BuildingRecord> Gates, Facility[] Facilities)
            Buildings(ReadOnlySpan<byte> tiles)
        {
            var table = ReadTable(layout.BuildingArray, layout.BuildingCount, BuildingStride, identity.Classes.Building, L.Terms.RecordBuilding);
            var castles = new Dictionary<int, BuildingRecord>();
            var gates = new Dictionary<int, BuildingRecord>();
            var facilities = new List<Facility>();
            for (int index = 0; index < layout.BuildingCount; index++)
            {
                var row = table[index];
                int tile = BinaryPrimitives.ReadUInt16LittleEndian(row[BuildingTileOffset..]);
                if (tile >= TileCount) continue;
                int type = row[BuildingTypeOffset];
                if (type is 1 or 2)
                {
                    // The underlying tile identifies the base even when its durability has reached zero.
                    int id = BinaryPrimitives.ReadUInt16LittleEndian(tiles[(tile * TileStride + TileBaseOffset)..]);
                    if (type == 1 && id is >= 1 and <= TribeLast) castles[id] = new(index, table.Address(index), row.ToArray());
                    if (type == 2 && id is >= GateFirst and <= GateLast) gates[id] = new(index, table.Address(index), row.ToArray());
                }
                else if (type is >= 3 and <= 17 && BinaryPrimitives.ReadUInt16LittleEndian(row[BuildingDurabilityOffset..]) > 0)
                    facilities.Add(Facility.FromBuilding(new(index, table.Address(index), row.ToArray())));
            }
            return (castles, gates, facilities.ToArray());
        }

        internal static (int Id, int Tile)[] Landmarks(ReadOnlySpan<byte> tiles)
        {
            var landmarks = new List<(int Id, int Tile)>();
            for (int i = 0; i < TileCount; i++)
                if (BinaryPrimitives.ReadUInt16LittleEndian(tiles[(i * TileStride + TileLandmarkOffset)..]) is var id and >= 1 and <= 100)
                    landmarks.Add((id, i));
            return landmarks.ToArray();
        }

        internal GateRecord[] Gates(Dictionary<int, BuildingRecord> gateBuildings)
        {
            var gates = new List<GateRecord>();
            byte[] gateBuffer = new byte[GateRead];
            for (int i = 0; layout.Gates is not null && i < layout.Gates.Length; i++)
            {
                int id = GateFirst + i;
                if (layout.Gates[i] == 0 || !TryRead(handle, layout.Gates[i], gateBuffer) ||
                    BitConverter.ToUInt64(gateBuffer, 0) != identity.Classes.Gate || BitConverter.ToUInt16(gateBuffer, CityFields.IdOffset) != id) continue;
                gates.Add(new GateRecord(id, layout.Gates[i], (byte[])gateBuffer.Clone(), gateBuildings.GetValueOrDefault(id)));
            }
            return gates.ToArray();
        }

        internal UnitRecord[] Units(ReadOnlySpan<byte> tiles, ReadOnlySpan<ushort> counties)
        {
            var table = ReadTable(layout.UnitArray, layout.UnitCount, UnitStride, identity.Classes.Unit, L.Terms.RecordUnit);
            var units = new List<UnitRecord>();
            for (int slot = 0; slot < layout.UnitCount; slot++)
            {
                var row = table[slot];
                if (BinaryPrimitives.ReadUInt16LittleEndian(row[UnitFields.KindOffset..]) == 0 ||
                    BinaryPrimitives.ReadUInt16LittleEndian(row[UnitFields.CommanderOffset..]) == 0) continue;
                int tile = BinaryPrimitives.ReadUInt16LittleEndian(row[UnitFields.TileOffset..]);
                units.Add(new UnitRecord(slot, table.Address(slot), row.ToArray(), tile < TileCount ? counties[tile] : 0)
                    { Terrain = UnitTerrainState.Read(tiles, tile) });
            }
            return units.ToArray();
        }

        internal MilitaryPointCaps? MilitaryCaps()
        {
            var readOnly = identity.DataProfile;
            if (!identity.Verified && readOnly?.MilitaryCapsRva is not > 0) return null;
            if (readOnly is not null && !ProfiledEdits.HasCode(readOnly, [CorpsFields.MilitaryPoints],
                guard => ReadBytes(handle, identity.ModuleBase + guard.Rva, guard.Length))) return null;
            ulong capsAt = identity.ModuleBase + (readOnly?.MilitaryCapsRva ?? MilitaryPointCaps.Rva);
            byte[] bytes = new byte[MilitaryPointCaps.Size];
            if (!TryRead(handle, capsAt, bytes)) return null;
            var caps = new MilitaryPointCaps(capsAt, bytes);
            return caps.Valid ? caps : null;
        }

        internal (Dictionary<int, ForceInfo> Forces, Dictionary<int, ForceRecord> ForceRecords,
            Dictionary<int, CorpsRecord> CorpsRecords, byte[] CorpsForce, ushort[] CorpsLeaders) Forces()
        {
            // Cities and officers belong to a corps; the corps record (+0x10) names the force.
            var forces = new Dictionary<int, ForceInfo>();
            var forceRecords = new Dictionary<int, ForceRecord>();
            var corpsRecords = new Dictionary<int, CorpsRecord>();
            var corpsForce = new byte[ForceCount];
            var corpsLeaders = new ushort[ForceCount];
            byte[] forceBuffer = new byte[ForceRead];
            byte[] corpsBuffer = new byte[CorpsRead];
            for (int i = 1; i < ForceCount; i++)
            {
                if (layout.Forces[i] != 0 && TryRead(handle, layout.Forces[i], forceBuffer) &&
                    BitConverter.ToUInt64(forceBuffer, 0) == identity.Classes.Force)
                {
                    forces[i] = new ForceInfo(i, BitConverter.ToUInt16(forceBuffer, 0x10), forceBuffer[ForceColorOffset],
                        CountryName(handle, identity, layout, forceBuffer[ForceCountryOffset]));
                    forceRecords[i] = new ForceRecord(i, layout.Forces[i], (byte[])forceBuffer.Clone());
                }
                if (layout.Corps[i] != 0 && TryRead(handle, layout.Corps[i], corpsBuffer) &&
                    BitConverter.ToUInt64(corpsBuffer, 0) == identity.Classes.Corps)
                {
                    corpsForce[i] = corpsBuffer[0x10];
                    corpsLeaders[i] = BitConverter.ToUInt16(corpsBuffer, CorpsLeaderOffset);
                    corpsRecords[i] = new CorpsRecord(i, layout.Corps[i], (byte[])corpsBuffer.Clone());
                }
            }
            return (forces, forceRecords, corpsRecords, corpsForce, corpsLeaders);
        }

        internal ItemRecord[] Items()
        {
            var table = ReadTable(layout.ItemArray, layout.ItemCount, ItemStride, identity.Classes.Item, L.Terms.RecordItem);
            var items = new List<ItemRecord>();
            for (int index = 1; index < layout.ItemCount; index++)
            {
                var row = table[index];
                if (IsNamedItem(row)) items.Add(new(index, table.Address(index), row.ToArray()));
            }
            return items.ToArray();
        }

        internal (int PlayerForce, bool Demo, (int Year, int Month, int Day)? Date, int Hour) State()
        {
            int playerForce = -1, hour = -1;
            bool demoFlag = false;
            (int Year, int Month, int Day)? date = null;
            byte[] state = new byte[StateRead], flags = new byte[4];
            if (layout.State != 0 && TryRead(handle, layout.State, state) && BitConverter.ToUInt64(state, 0) == identity.Classes.World &&
                TryRead(handle, layout.State + StateFlagsOffset, flags))
            {
                playerForce = state[StatePlayerForceOffset];
                demoFlag = (BitConverter.ToUInt32(flags) & DemoPlayFlag) != 0;
                int year = BitConverter.ToUInt16(state, StateYearOffset), month = state[StateYearOffset + 2], day = state[StateYearOffset + 3];
                if (year is > 100 and < 400 && month is >= 1 and <= 12 && day is >= 1 and <= 31) date = (year, month, day);
                hour = state[StateHourOffset];
            }
            return (playerForce, demoFlag, date, hour);
        }
    }
}

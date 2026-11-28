using System;
using System.Collections.Generic;
using BepInEx;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using Fika.Core.Modding;
using Fika.Core.Modding.Events;
using Fika.Core.Networking;
using Fika.Core.Networking.LiteNetLib;
using Fika.Core.Networking.LiteNetLib.Utils;
using UnityEngine;

namespace DoorResync
{
    public sealed class CompactDoorReport : INetSerializable
    {
        public const int Limit = 64;
        public int Round;
        public byte Count;
        public readonly int[] Id = new int[Limit];
        public ulong OpenMask;

        public void Serialize(NetDataWriter writer)
        {
            writer.Put(Round);
            writer.Put(Count);
            if (Count == 0) return;
            // IDs are unique and sorted. When the span equals count - 1, IDs are implicit.
            long span = (long)Id[Count - 1] - Id[0];
            byte width = span == Count - 1 ? (byte)0 :
                span <= byte.MaxValue ? (byte)1 : span <= ushort.MaxValue ? (byte)2 : (byte)4;
            writer.Put(width);
            writer.Put(Id[0]);
            for (int i = 1; width != 0 && i < Count; i++)
            {
                if (width == 1) writer.Put((byte)((long)Id[i] - Id[0]));
                else if (width == 2) writer.Put((ushort)((long)Id[i] - Id[0]));
                else writer.Put(Id[i]);
            }
            if (Count > 56) writer.Put(OpenMask);
            else for (int i = 0; i < Count; i += 8) writer.Put((byte)(OpenMask >> i));
        }

        public void Deserialize(NetDataReader reader)
        {
            Round = reader.GetInt();
            Count = reader.GetByte();
            OpenMask = 0;
            if (Count > Limit) throw new FormatException("Oversized door report");
            if (Count == 0) return;
            byte width = reader.GetByte();
            if (width != 0 && width != 1 && width != 2 && width != 4)
                throw new FormatException("Invalid door ID encoding");
            Id[0] = reader.GetInt();
            int first = Id[0];
            switch (width)
            {
                case 0:
                    for (int i = 1; i < Count; i++) Id[i] = first + i;
                    break;
                case 1:
                    for (int i = 1; i < Count; i++) Id[i] = first + reader.GetByte();
                    break;
                case 2:
                    for (int i = 1; i < Count; i++) Id[i] = first + reader.GetUShort();
                    break;
                default:
                    for (int i = 1; i < Count; i++) Id[i] = reader.GetInt();
                    break;
            }
            if (Count > 56) OpenMask = reader.GetULong();
            else for (int i = 0; i < Count; i += 8) OpenMask |= (ulong)reader.GetByte() << i;
        }
    }
    internal struct BatchHistory
    {
        public Door[] Doors;
        public byte RoundsToSettle;
        public CompactDoorReport SettledReport;
        public CompactDoorReport Report;
        public ulong ReportSelection;
        public ulong ReportOpen;
        public bool NeedsRefresh;
        public ulong Eligible;
        public ulong Open;
        private ulong previousEligible;
        private ulong previousOpen;
        private ulong lastChanges;
        private ulong olderChanges;

        public ulong Select(ulong eligible, ulong open, bool audit)
        {
            // Each bit follows one door across rounds. Becoming eligible again starts
            // a fresh three-report window, even if the door returned to its old state.
            ulong changes = eligible & (~previousEligible | (open ^ previousOpen));
            ulong selected = audit ? eligible : eligible & (changes | lastChanges | olderChanges);
            olderChanges = lastChanges & eligible;
            lastChanges = changes;
            previousEligible = eligible;
            previousOpen = open;
            return selected;
        }
    }
    [BepInPlugin("local.fika.doorresync", "Fika Door Resync", "0.4.2")]
    [BepInDependency("com.fika.core", "2.4.6")]
    public sealed class Plugin : BaseUnityPlugin
    {
        private IFikaNetworkManager manager;
        private World indexedWorld;
        private readonly List<Door> doors = new List<Door>();
        private int[] sortedIds = Array.Empty<int>();
        private readonly Dictionary<int, int> indexById = new Dictionary<int, int>();
        private Observation[] observations = Array.Empty<Observation>();
        private BatchHistory[] history = Array.Empty<BatchHistory>();
        private readonly CompactDoorReport emptyReport = new CompactDoorReport();
        private int cursor;
        private float nextScan;
        private int round;

        private struct Observation
        {
            public int Round;
            public EDoorState Host;
            public EDoorState Local;
        }

        private void Awake()
        {
            enabled = false;
            FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerCreatedEvent>(Created);
            FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerDestroyedEvent>(Destroyed);
        }

        private void OnDestroy()
        {
            ResetIndex();
            FikaEventDispatcher.UnsubscribeEvent<FikaNetworkManagerCreatedEvent>(Created);
            FikaEventDispatcher.UnsubscribeEvent<FikaNetworkManagerDestroyedEvent>(Destroyed);
        }

        private void Created(FikaNetworkManagerCreatedEvent e)
        {
            ResetIndex();
            nextScan = 0;
            manager = e.Manager;
            enabled = manager is FikaServer;
            if (manager is FikaClient client)
                client.RegisterPacket<CompactDoorReport>(packet =>
                {
                    if (ReferenceEquals(manager, client)) Receive(packet);
                });
        }

        private void Destroyed(FikaNetworkManagerDestroyedEvent e)
        {
            if (!ReferenceEquals(manager, e.Manager)) return;
            enabled = false;
            manager = null;
            ResetIndex();
        }

        private void ResetIndex()
        {
            if (history.Length != 0)
                foreach (var door in doors)
                    if (!ReferenceEquals(door, null)) door.OnDoorStateChanged -= DoorChanged;
            indexedWorld = null;
            doors.Clear();
            indexById.Clear();
            sortedIds = Array.Empty<int>();
            observations = Array.Empty<Observation>();
            history = Array.Empty<BatchHistory>();
            cursor = 0;
        }

        private bool Ready()
        {
            var game = Singleton<GameWorld>.Instance;
            var world = game == null ? null : game.World;
            if (world == null || world.Interactables == null) return false;
            if (ReferenceEquals(world, indexedWorld)) return doors.Count > 0;
            ResetIndex();
            indexedWorld = world;
            foreach (var item in world.WorldInteractiveObjects())
            {
                if (item == null || item.GetType() != typeof(Door) || item.Id == null) continue;
                if (CanRegister((Door)item) && world.Interactables.TryGetValue(item.Id, out int id) && id == item.NetId)
                    doors.Add((Door)item);
            }
            doors.Sort((a, b) => a.NetId.CompareTo(b.NetId));
            sortedIds = new int[doors.Count];
            for (int i = 0; i < doors.Count; i++) sortedIds[i] = doors[i].NetId;
            for (int i = 0; i < doors.Count; i++) indexById[sortedIds[i]] = i;
            if (manager is FikaServer)
            {
                history = new BatchHistory[(doors.Count + CompactDoorReport.Limit - 1) / CompactDoorReport.Limit];
                for (int i = 0; i < history.Length; i++)
                {
                    int start = i * CompactDoorReport.Limit;
                    var batchDoors = new Door[Math.Min(CompactDoorReport.Limit, doors.Count - start)];
                    doors.CopyTo(start, batchDoors, 0, batchDoors.Length);
                    history[i].Doors = batchDoors;
                    history[i].NeedsRefresh = true;
                }
                foreach (var door in doors) door.OnDoorStateChanged += DoorChanged;
            }
            else
            {
                observations = new Observation[doors.Count];
            }
            return doors.Count > 0;
        }

        private void DoorChanged(WorldInteractiveObject item, EDoorState previous, EDoorState current)
        {
            if (indexById.TryGetValue(item.NetId, out int index))
                history[index / CompactDoorReport.Limit].NeedsRefresh = true;
        }

        private static bool AllowsInteraction(Door door)
        {
            return door.Operatable && !door.NoInteractionsAllowed && !door.IsBroken;
        }

        private static bool CanRegister(Door door)
        {
            if (!AllowsInteraction(door)) return false;
            // Locked map props can share the Door class with usable key doors.
            return door.DoorState != EDoorState.Locked || !string.IsNullOrEmpty(door.KeyId)
                || door.CanBeBreached || door.HasSkillRequirement;
        }

        private static bool Ordinary(EDoorState state)
        {
            return state == EDoorState.Open || state == EDoorState.Shut;
        }

        private void Update()
        {
            float now = Time.unscaledTime;
            if (cursor == 0 && now < nextScan) return;
            var host = (FikaServer)manager;
            if (cursor == 0)
            {
                nextScan = now + 3f;
                if (!host || host.NetServer == null || host.NetServer.ConnectedPeersCount == 0 || !Ready()) return;
                round++;
            }
            var outbound = Prepare();
            if (outbound.Count > 0)
            {
                var packet = outbound;
                host.SendData(ref packet, DeliveryMethod.Unreliable);
            }
            if (cursor == doors.Count) cursor = 0;
        }

        // Host batch preparation
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private CompactDoorReport Prepare()
        {
            int start = cursor;

            int batch = (int)((uint)start / CompactDoorReport.Limit);
            ref var snapshot = ref history[batch];
            int count = snapshot.Doors.Length;
            // Refresh on events and periodically catch direct field edits and destroyed objects.
            if (snapshot.NeedsRefresh || ((round + batch) & 15) == 0)
            {
                Refresh(ref snapshot);
            }
            cursor += count;
            bool audit = ((round - 1 + batch) & 3) < 2;
            if (snapshot.SettledReport != null)
            {
                if (!audit) return emptyReport;
                snapshot.SettledReport.Round = round;
                return snapshot.SettledReport;
            }
            return PrepareChanged(ref snapshot, start, count, audit);
        }

        private CompactDoorReport PrepareChanged(ref BatchHistory snapshot, int start, int count, bool audit)
        {
            if (snapshot.RoundsToSettle > 0) snapshot.RoundsToSettle--;
            ulong reportOpen = snapshot.Open;
            ulong selected = snapshot.Select(snapshot.Eligible, reportOpen, audit);
            if (selected == 0)
            {
                if (snapshot.Eligible == 0) snapshot.SettledReport = emptyReport;
                return emptyReport;
            }
            var outbound = snapshot.Report;
            if (outbound == null) snapshot.Report = outbound = new CompactDoorReport();
            if (selected != snapshot.ReportSelection || snapshot.ReportOpen != reportOpen)
            {
                Fill(outbound, start, count, selected, reportOpen);
                snapshot.ReportSelection = selected;
                snapshot.ReportOpen = reportOpen;
            }
            if (snapshot.RoundsToSettle == 0 && selected == snapshot.Eligible) snapshot.SettledReport = outbound;
            outbound.Round = round;
            return outbound;
        }
        private static void Refresh(ref BatchHistory snapshot)
        {
            ulong eligible = 0;
            ulong open = 0;
            var batchDoors = snapshot.Doors;
            // A homogeneous batch can be validated without rebuilding two bit masks.
            // On any mismatch the full read below still runs in this same sweep.
            ulong full = ulong.MaxValue >> (CompactDoorReport.Limit - batchDoors.Length);
            if (snapshot.Eligible == full && (snapshot.Open == 0 || snapshot.Open == full))
            {
                var expected = snapshot.Open == 0 ? EDoorState.Shut : EDoorState.Open;
                int i = 0;
                for (; i < batchDoors.Length; i++)
                {
                    var door = batchDoors[i];
                    if (!door || !AllowsInteraction(door) || door.DoorState != expected) break;
                }
                if (i == batchDoors.Length)
                {
                    snapshot.NeedsRefresh = false;
                    return;
                }
            }
            for (int i = 0; i < batchDoors.Length; i++)
            {
                Door door = batchDoors[i];
                if (!door || !AllowsInteraction(door)) continue;
                var state = door.DoorState;
                if (!Ordinary(state)) continue;
                ulong bit = 1UL << i;
                eligible |= bit;
                if (state == EDoorState.Open) open |= bit;
            }
            if (snapshot.Eligible != eligible || snapshot.Open != open)
            {
                snapshot.RoundsToSettle = 3;
                snapshot.SettledReport = null;
            }
            snapshot.Eligible = eligible;
            snapshot.Open = open;
            snapshot.NeedsRefresh = false;
        }
        private void Fill(CompactDoorReport outbound, int start, int count, ulong selected, ulong reportOpen)
        {
            outbound.Count = 0;
            outbound.OpenMask = 0;
            ulong all = ulong.MaxValue >> (CompactDoorReport.Limit - count);
            if (selected == all)
            {
                Array.Copy(sortedIds, start, outbound.Id, 0, count);
                outbound.Count = (byte)count;
                outbound.OpenMask = reportOpen;
            }
            else
            {
                for (int i = 0; selected != 0; i++, selected >>= 1, reportOpen >>= 1)
                {
                    if ((selected & 1) == 0) continue;
                    int slot = outbound.Count++;
                    outbound.Id[slot] = sortedIds[start + i];
                    outbound.OpenMask |= (reportOpen & 1) << slot;
                }
            }
        }
        private void Receive(CompactDoorReport packet)
        {
            if (packet.Round < 1 || !Ready()) return;
            int nextIndex = 0;
            for (int i = 0; i < packet.Count; i++)
            {
                int id = packet.Id[i];
                int index = nextIndex;
                // Host reports follow the sorted registry, including when IDs are far apart.
                if (index >= sortedIds.Length || sortedIds[index] != id)
                {
                    if (!indexById.TryGetValue(id, out index)) continue;
                }
                nextIndex = index + 1;
                Door door = doors[index];
                if (!door) continue;
                var last = observations[index];
                if (last.Round >= packet.Round) continue;
                var host = (packet.OpenMask & (1UL << i)) != 0 ? EDoorState.Open : EDoorState.Shut;
                var local = door.DoorState;
                observations[index] = new Observation { Round = packet.Round, Host = host, Local = local };
                if (host == local || !Ordinary(local) || !AllowsInteraction(door) ||
                    last.Round != packet.Round - 1 || last.Host != host || last.Local != local) continue;
                door.SetInitialSyncState(new WorldInteractiveObject.InteractiveObjectStatusInfo
                {
                    NetId = id, State = (byte)host, IsBroken = false
                });
                Logger.LogDebug($"Corrected door {id} from {local} to {host}");
            }
        }
    }
}

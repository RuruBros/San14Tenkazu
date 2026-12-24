#if LOCAL_DEVELOPER
using System.Collections.Immutable;

namespace San14Tenkazu;

internal static partial class GameMemory
{
    internal sealed partial class AdvancedPermit
    {
        // Only direct, protected receipts are read from another build. A transfer
        // is never written to the target's receipt directory, even after use.
        private static class PriorTrials
        {
            private static string Block(string root, GameIdentity reader, AdvancedTrial kind) =>
                Path.Combine(root, "compatibility", "transfer-blocks", reader.ExeHash, kind + ".dpapi");

            internal static void Withdraw(string root, GameIdentity reader, AdvancedTrial kind, string path)
            {
                // A failed retry, interrupted use or explicit deletion must not
                // resurrect the same operation from another build on restart.
                if (reader.ReadOnly) ReloadStore.WriteValue(Block(root, reader, kind), reader.ExeHash);
                try { File.Delete(path); }
                catch (DirectoryNotFoundException) { }
            }

            internal static void RequireOriginal<T>(GameIdentity reader, AdvancedTrial kind, string path, T direct)
                where T : class, ITrialReceipt
            {
                if (!reader.ReadOnly || direct.ExeHash == reader.ExeHash || !TrialFingerprint.Hash(direct.ExeHash) ||
                    direct.Fingerprint is null || !direct.ValidFor(reader, kind))
                    throw new InvalidDataException("Missing original verification.");
                string origin = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(path))!, direct.ExeHash, kind + ".dpapi");
                if (!direct.Equals(ReloadStore.ReadValue<T>(origin)))
                    throw new InvalidDataException("The original verification was removed or replaced.");
            }

            internal static void Restore<T>(string root, GameIdentity reader, AdvancedTrial kind, string path, T direct)
                where T : class, ITrialReceipt
            {
                if (direct.ExeHash == reader.ExeHash) ReloadStore.WriteValue(path, direct);
                else RequireOriginal(reader, kind, path, direct);
                if (!reader.ReadOnly) return;
                try { File.Delete(Block(root, reader, kind)); }
                catch (DirectoryNotFoundException) { }
            }

            internal static void Discover<T>(string root, string folder, GameIdentity reader, AdvancedReview live,
                IEnumerable<AdvancedTrial> kinds, ImmutableDictionary<AdvancedTrial, T>.Builder rows,
                ImmutableDictionary<AdvancedTrial, ReceiptState>.Builder issues, CancellationToken token)
                where T : class, ITrialReceipt
            {
                if (!reader.ReadOnly || !ReloadRecord.Supports(reader)) return;
                foreach (var kind in rows.Keys.Where(k => rows[k].ExeHash != reader.ExeHash).ToArray())
                    rows.Remove(kind);
                foreach (var kind in issues.Keys.Where(k => issues[k] is ReceiptState.Incomplete or ReceiptState.LayoutChanged
                    or ReceiptState.CodeChanged or ReceiptState.RulesChanged).ToArray())
                    issues.Remove(kind);
                string directory = Path.Combine(root, "compatibility", folder);
                if (!Directory.Exists(directory)) return;
                var available = kinds.Where(k => !rows.ContainsKey(k) && !issues.ContainsKey(k)).ToHashSet();
                if (available.Count == 0) return;
                var held = new Dictionary<AdvancedTrial, ReceiptState>();
                try
                {
                    foreach (var kind in available.ToArray())
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            string? block = ReloadStore.ReadValue<string>(Block(root, reader, kind));
                            if (block is not null && block != reader.ExeHash)
                                throw new InvalidDataException("Mismatched transfer block.");
                            if (block is not null ||
                                ReloadStore.ReadValue<T>(Path.Combine(directory, reader.ExeHash, kind + ".dpapi")) is not null)
                                available.Remove(kind);
                        }
                        catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
                        {
                            // A missing block permits discovery. An unreadable one never does.
                            available.Remove(kind);
                            issues[kind] = ReceiptState.Incomplete;
                            System.Diagnostics.Trace.TraceWarning($"Current verification lookup failed for {kind}: {error.Message}");
                        }
                    }
                    if (available.Count == 0) return;
                    foreach (string path in Directory.EnumerateDirectories(directory).Order(StringComparer.Ordinal))
                    {
                        token.ThrowIfCancellationRequested();
                        string source = Path.GetFileName(path);
                        if (!TrialFingerprint.Hash(source) || source == reader.ExeHash) continue;
                        try
                        {
                            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                        {
                            foreach (var kind in available) held.TryAdd(kind, ReceiptState.Incomplete);
                            System.Diagnostics.Trace.TraceWarning($"Previous verification folder unavailable: {error.Message}");
                            continue;
                        }
                        foreach (var kind in available)
                        {
                            token.ThrowIfCancellationRequested();
                            try
                            {
                                var entry = ReloadStore.ReadValue<T>(Path.Combine(path, kind + ".dpapi"));
                                if (entry is null) continue;
                                if (entry.ExeHash != source) throw new InvalidDataException("Mismatched source.");
                                var verdict = TrialFingerprint.Compare(reader, kind, source, entry.Contract, entry.Fingerprint, live);
                                if (verdict != TransferDecision.Matched)
                                {
                                    held.TryAdd(kind, verdict switch
                                    {
                                        TransferDecision.Layout => ReceiptState.LayoutChanged,
                                        TransferDecision.Code => ReceiptState.CodeChanged,
                                        TransferDecision.Rules => ReceiptState.RulesChanged,
                                        _ => ReceiptState.Incomplete
                                    });
                                    continue;
                                }
                                if (!entry.ValidFor(reader, kind)) throw new InvalidDataException("Invalid receipt.");
                                if (!rows.TryGetValue(kind, out var prior) || entry.CheckedUtc > prior.CheckedUtc)
                                    rows[kind] = entry;
                            }
                            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
                            {
                                held.TryAdd(kind, ReceiptState.Incomplete);
                                System.Diagnostics.Trace.TraceWarning($"Previous verification rejected for {kind}: {error.Message}");
                            }
                        }
                    }
                }
                catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
                {
                    foreach (var kind in available)
                    {
                        rows.Remove(kind);
                        issues[kind] = ReceiptState.Incomplete;
                    }
                    System.Diagnostics.Trace.TraceWarning($"Prior verification lookup failed: {error.Message}");
                    return;
                }
                foreach (var (kind, issue) in held)
                    if (!rows.ContainsKey(kind)) issues[kind] = issue;
            }
        }
    }
}
#endif

using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;

namespace MDDFoundation
{
    /// <summary>
    /// One line per file transfer, written to <c>FileCopy_log.txt</c> in the application's log
    /// directory (see <see cref="FoundationAppPaths.ResolveLogFile"/>). The file rotates at
    /// <see cref="MaxFileSizeBytes"/> and one rotated file is kept, so the log never exceeds
    /// roughly twice that size. A typical line is 700-900 bytes, so each 5 MB file holds several
    /// thousand transfers.
    ///
    /// <see cref="FileCopyExtensions.CopyToAsyncSequentialReadChunked"/> and
    /// <see cref="FileCopyExtensions.CopyToAsyncWindowsNative"/> record every completed, failed or
    /// cancelled transfer automatically. Other copy routines can call <see cref="Write"/> so their
    /// results land in the same log. Writes are queued to the shared <see cref="FoundationLogger"/>
    /// worker and never throw into the copy.
    /// </summary>
    public static class FileCopyLog
    {
        public const string DefaultFileName = "FileCopy_log.txt";
        public const long MaxFileSizeBytes = 5L * 1024 * 1024;
        public const int MaxRotatedFiles = 1;

        private static readonly object ConfigureLock = new object();
        private static string? configuredFullFileName;
        private static volatile string fileName = DefaultFileName;

        private static readonly Lazy<string> AppIdentity = new Lazy<string>(BuildAppIdentity);

        /// <summary>Turns logging off for this process. On by default.</summary>
        public static bool Enabled { get; set; } = true;

        /// <summary>File name (resolved into the log directory) or a rooted path.</summary>
        public static string FileName
        {
            get => fileName;
            set => fileName = string.IsNullOrWhiteSpace(value) ? DefaultFileName : value;
        }

        public static string FullFileName => FoundationLogger.Default.ResolveLogFileName(FileName);

        /// <summary>Loaded MDDFoundation version: manual source version plus build timestamp.</summary>
        public static string LibraryVersion { get; } = GetInformationalVersion(typeof(FileCopyLog).Assembly);

        /// <summary>
        /// Records one transfer. <paramref name="engine"/> names the copy routine; anything in
        /// <paramref name="note"/> (for example a benchmark run number) is appended verbatim.
        /// </summary>
        public static void Write(FileCopyProgress progress, string engine, string? note = null)
        {
            if (!Enabled || progress == null) return;

            try
            {
                var target = FileName;
                EnsureConfigured(target);
                FoundationLogger.Default.Write(Format(progress, engine, note), FoundationLogLevel.Info, "FileCopy", fileName: target);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
        }

        public static string Format(FileCopyProgress progress, string engine, string? note = null)
        {
            var outcome = progress.Cancelled ? "CANCELLED"
                : progress.HasError ? "FAILED"
                : progress.IsCompleted ? "OK"
                : "INCOMPLETE";

            var elapsed = progress.Stopwatch?.Elapsed ?? TimeSpan.Zero;
            var copiedBytes = Math.Max(0, progress.BytesCopied - progress.BytesStart);

            var sb = new StringBuilder(900);
            sb.Append(outcome);
            sb.Append(" | ").Append(progress.FileName);
            sb.Append(" | ").Append(MiB(progress.FileSizeBytes)).Append(" MB");
            sb.Append(" | ").Append(RateText(copiedBytes, elapsed)).Append(" MB/s");
            sb.Append(" | ").Append(elapsed.TotalSeconds.ToString("N1")).Append(" s");
            if (progress.BytesStart > 0)
                sb.Append(" | resumedFrom=").Append(MiB(progress.BytesStart)).Append(" MB");
            if (!progress.IsCompleted)
                sb.Append(" | copied=").Append(MiB(copiedBytes)).Append(" MB");
            sb.Append(" | src=").Append(progress.SourceFile?.FullName);
            sb.Append(" | dst=").Append(progress.Destinations == null
                ? ""
                : string.Join("; ", progress.Destinations.Where(d => d != null).Select(d => d.FullName)));
            sb.Append(" | engine=").Append(engine);
            sb.Append(" | params=").Append(OneLine(progress.DiagnosticInfo));
            if (!string.IsNullOrWhiteSpace(progress.DiagnosticSummary))
                sb.Append(" | stages=").Append(OneLine(progress.DiagnosticSummary));
            if (progress.HasError)
                sb.Append(" | error=").Append(OneLine(progress.ErrorMessage));
            if (!string.IsNullOrWhiteSpace(note))
                sb.Append(" | note=").Append(OneLine(note));
            sb.Append(" | ").Append(AppIdentity.Value);
            return sb.ToString();
        }

        private static void EnsureConfigured(string target)
        {
            var full = FoundationLogger.Default.ResolveLogFileName(target);
            if (string.Equals(configuredFullFileName, full, StringComparison.OrdinalIgnoreCase)) return;

            lock (ConfigureLock)
            {
                if (string.Equals(configuredFullFileName, full, StringComparison.OrdinalIgnoreCase)) return;

                FoundationLogger.Default.Configure(target, new FoundationLogger.FoundationLogOptions
                {
                    MaxFileSizeBytes = MaxFileSizeBytes,
                    MaxRotatedFiles = MaxRotatedFiles,
                    PruneOnRotate = true
                });
                configuredFullFileName = full;
            }
        }

        private static string MiB(long bytes) => (bytes / 1024.0 / 1024.0).ToString("N1");

        private static string RateText(long bytes, TimeSpan elapsed) =>
            elapsed.TotalSeconds <= 0 ? "0.0" : (bytes / 1024.0 / 1024.0 / elapsed.TotalSeconds).ToString("N1");

        private static string OneLine(string? text) =>
            string.IsNullOrEmpty(text) ? "" : text!.Replace("\r", " ").Replace("\n", " ").Replace(" | ", " / ");

        private static string GetInformationalVersion(Assembly assembly)
        {
            try
            {
                return assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                    ?? assembly.GetName().Version?.ToString()
                    ?? "(unknown)";
            }
            catch
            {
                return "(unknown)";
            }
        }

        private static string BuildAppIdentity()
        {
            string process;
            try { process = Process.GetCurrentProcess().ProcessName; }
            catch { process = "(unknown)"; }

            // Old-style .NET Framework projects keep their manual version in AssemblyVersion;
            // SDK projects may pin AssemblyVersion and carry it in the informational version.
            // Record both so either convention can be read back.
            var entry = Assembly.GetEntryAssembly();
            var appVersion = entry == null
                ? "(none)"
                : $"{entry.GetName().Version} ({GetInformationalVersion(entry)})";

            return $"host={Environment.MachineName}; app={process} {appVersion}; MDDFoundation={LibraryVersion}";
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Sync2.Core.Profiles
{
    /// <summary>
    /// Makes folder paths in profiles dynamic:
    /// <list type="bullet">
    /// <item>Date/time macros: <c>%date%</c> (2026-11-18), <c>%time%</c> (14-30-05), <c>%timestamp%</c>, <c>%year%</c>,
    /// <c>%month%</c>, <c>%day%</c>, <c>%hour%</c>, <c>%min%</c>, <c>%sec%</c>, <c>%weekday%</c> (Mon).</item>
    /// <item>Environment variables such as <c>%UserProfile%</c>.</item>
    /// <item>A leading <c>[Label]</c> names a drive by its volume label, so a USB drive is found whatever letter it gets:
    /// <c>[BACKUP-USB]\Docs</c>.</item>
    /// </list>
    /// </summary>
    public static class PathMacros
    {
        private static readonly Regex VolumeLabelPrefix = new Regex(@"^\[(?<label>[^\]]+)\](?<rest>.*)$", RegexOptions.CultureInvariant);

        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        /// <summary>True when the path starts with a <c>[VolumeLabel]</c> that still has to be looked up.</summary>
        public static bool HasVolumeLabel(string path)
        {
            return !string.IsNullOrEmpty(path) && VolumeLabelPrefix.IsMatch(path.TrimStart());
        }

        /// <summary>Expands date/time macros and environment variables (not volume labels).</summary>
        public static string ExpandText(string path, DateTime now)
        {
            if (string.IsNullOrEmpty(path))
                return path ?? string.Empty;

            string text = path;
            text = ReplaceToken(text, "%timestamp%", now.ToString("yyyy-MM-dd HHmmss", Invariant));
            text = ReplaceToken(text, "%date%", now.ToString("yyyy-MM-dd", Invariant));
            text = ReplaceToken(text, "%time%", now.ToString("HH-mm-ss", Invariant));
            text = ReplaceToken(text, "%year%", now.ToString("yyyy", Invariant));
            text = ReplaceToken(text, "%month%", now.ToString("MM", Invariant));
            text = ReplaceToken(text, "%day%", now.ToString("dd", Invariant));
            text = ReplaceToken(text, "%hour%", now.ToString("HH", Invariant));
            text = ReplaceToken(text, "%min%", now.ToString("mm", Invariant));
            text = ReplaceToken(text, "%sec%", now.ToString("ss", Invariant));
            text = ReplaceToken(text, "%weekday%", now.ToString("ddd", Invariant));
            return Environment.ExpandEnvironmentVariables(text);
        }

        /// <summary>Expands macros and environment variables and looks up a leading volume label.</summary>
        /// <exception cref="DirectoryNotFoundException">No connected drive has the label.</exception>
        /// <exception cref="InvalidOperationException">Several drives have the label.</exception>
        public static string Resolve(string path, DateTime now)
        {
            return Resolve(path, now, FindVolumeRoot);
        }

        /// <param name="volumeLookup">Maps a volume label to the root of the drive, e.g. "E:\"; throws when not found.</param>
        public static string Resolve(string path, DateTime now, Func<string, string> volumeLookup)
        {
            if (string.IsNullOrWhiteSpace(path))
                return path ?? string.Empty;

            string text = ExpandText(path, now).Trim();
            Match match = VolumeLabelPrefix.Match(text);
            if (!match.Success)
                return text;

            string root = volumeLookup(match.Groups["label"].Value);
            string rest = match.Groups["rest"].Value.TrimStart('\\', '/');
            return rest.Length == 0 ? root : Path.Combine(root, rest);
        }

        private static string ReplaceToken(string text, string token, string value)
        {
            return Regex.Replace(text, Regex.Escape(token), m => value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        private static string FindVolumeRoot(string label)
        {
            List<DriveInfo> matches = new List<DriveInfo>();
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.IsReady && string.Equals(drive.VolumeLabel, label, StringComparison.OrdinalIgnoreCase))
                        matches.Add(drive);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }

            if (matches.Count == 1)
                return matches[0].RootDirectory.FullName;
            if (matches.Count == 0)
                throw new DirectoryNotFoundException("No connected drive has the volume label \"" + label + "\".");

            throw new InvalidOperationException("Several drives have the volume label \"" + label + "\": "
                                                + string.Join(", ", matches.Select(d => d.Name)));
        }
    }
}

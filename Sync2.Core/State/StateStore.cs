using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Sync2.Core.Models;

namespace Sync2.Core.State
{
    /// <summary>
    /// Persists the last-sync snapshot per profile as JSON under %AppData%\Sync2\state (or any folder).
    /// Writes are atomic (temp file, then replace), so a crash never leaves a half-written snapshot.
    /// </summary>
    public sealed class StateStore
    {
        private const int CurrentVersion = 1;
        private static readonly Regex ValidId = new Regex(@"^[A-Za-z0-9_\-]{1,64}$", RegexOptions.CultureInvariant);

        private sealed class StateFile
        {
            public int Version { get; set; }
            public DateTime CreatedUtc { get; set; }
            public Dictionary<string, SnapshotEntry> Entries { get; set; }
        }

        private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            DateTimeZoneHandling = DateTimeZoneHandling.Utc,
            DateFormatHandling = DateFormatHandling.IsoDateFormat,
            Formatting = Formatting.None
        };

        private readonly string _directory;

        public StateStore(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
                throw new ArgumentException("State folder is empty.", nameof(directory));
            _directory = directory;
        }

        public static string DefaultDirectory
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                    "Sync2", "state");
            }
        }

        /// <summary>
        /// Returns the stored snapshot, or null when there is none. An unreadable (corrupt) file is renamed to
        /// <c>.corrupt-yyyyMMddHHmmss</c> and treated as "no snapshot", which is the safe side: two-way mode
        /// then never propagates deletions it cannot prove.
        /// </summary>
        public SyncSnapshot Load(string profileId)
        {
            string path = GetPath(profileId);
            if (!File.Exists(path))
                return null;

            try
            {
                StateFile file;
                JsonSerializer serializer = JsonSerializer.Create(Settings);
                using (StreamReader reader = new StreamReader(path, Encoding.UTF8))
                using (JsonTextReader json = new JsonTextReader(reader))
                {
                    file = serializer.Deserialize<StateFile>(json);
                }

                if (file == null || file.Entries == null)
                    throw new JsonSerializationException("Empty state file.");
                if (file.Version != CurrentVersion)
                    throw new InvalidDataException("Unsupported state file version " + file.Version + ".");

                SyncSnapshot snapshot = new SyncSnapshot();
                snapshot.CreatedUtc = file.CreatedUtc;
                foreach (KeyValuePair<string, SnapshotEntry> entry in file.Entries)
                    snapshot.Entries[entry.Key] = entry.Value;
                return snapshot;
            }
            catch (JsonException)
            {
                QuarantineCorruptFile(path);
                return null;
            }
            catch (InvalidDataException)
            {
                QuarantineCorruptFile(path);
                return null;
            }
        }

        public void Save(string profileId, SyncSnapshot snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));

            string path = GetPath(profileId);
            Directory.CreateDirectory(_directory);
            string tempPath = path + ".tmp";

            StateFile file = new StateFile();
            file.Version = CurrentVersion;
            file.CreatedUtc = snapshot.CreatedUtc;
            file.Entries = snapshot.Entries;

            JsonSerializer serializer = JsonSerializer.Create(Settings);
            using (FileStream stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (StreamWriter writer = new StreamWriter(stream, new UTF8Encoding(false)))
            using (JsonTextWriter json = new JsonTextWriter(writer))
            {
                serializer.Serialize(json, file);
            }

            if (File.Exists(path))
                File.Replace(tempPath, path, null);
            else
                File.Move(tempPath, path);
        }

        public void Delete(string profileId)
        {
            string path = GetPath(profileId);
            if (File.Exists(path))
                File.Delete(path);
        }

        private string GetPath(string profileId)
        {
            if (profileId == null || !ValidId.IsMatch(profileId))
                throw new ArgumentException(
                    "Profile id must be 1-64 characters: letters, digits, '_' or '-'.", nameof(profileId));
            return Path.Combine(_directory, profileId + ".state.json");
        }

        private static void QuarantineCorruptFile(string path)
        {
            string target = path + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            try
            {
                File.Move(path, target);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}

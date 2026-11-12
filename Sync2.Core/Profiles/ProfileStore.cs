using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace Sync2.Core.Profiles
{
    /// <summary>File content: all profiles plus the one that was selected last.</summary>
    public sealed class ProfileData
    {
        public ProfileData()
        {
            Profiles = new List<SyncProfile>();
        }

        public string LastProfileId { get; set; }
        public List<SyncProfile> Profiles { get; set; }
    }

    /// <summary>Stores profiles in one JSON file (default %AppData%\Sync2\profiles.json) with atomic writes.</summary>
    public sealed class ProfileStore
    {
        private static readonly JsonSerializerSettings Settings = CreateSettings();

        private readonly string _path;

        public ProfileStore(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("Profile file path is empty.", nameof(filePath));
            _path = filePath;
        }

        public static string DefaultPath
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                    "Sync2", "profiles.json");
            }
        }

        /// <summary>
        /// Returns the stored profiles, or an empty set when there is no file. An unreadable file is renamed to
        /// <c>.corrupt-yyyyMMddHHmmss</c> (so nothing is lost) and an empty set is returned.
        /// </summary>
        public ProfileData Load()
        {
            if (!File.Exists(_path))
                return new ProfileData();

            try
            {
                string json = File.ReadAllText(_path, Encoding.UTF8);
                ProfileData data = JsonConvert.DeserializeObject<ProfileData>(json, Settings);
                if (data == null)
                    throw new JsonSerializationException("Empty profile file.");
                if (data.Profiles == null)
                    data.Profiles = new List<SyncProfile>();
                return data;
            }
            catch (JsonException)
            {
                string target = _path + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                try
                {
                    File.Move(_path, target);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
                return new ProfileData();
            }
        }

        public void Save(ProfileData data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));

            string directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            string tempPath = _path + ".tmp";
            File.WriteAllText(tempPath, JsonConvert.SerializeObject(data, Settings), new UTF8Encoding(false));

            if (File.Exists(_path))
                File.Replace(tempPath, _path, null);
            else
                File.Move(tempPath, _path);
        }

        private static JsonSerializerSettings CreateSettings()
        {
            JsonSerializerSettings settings = new JsonSerializerSettings();
            settings.Formatting = Formatting.Indented;
            settings.Converters.Add(new StringEnumConverter());
            return settings;
        }
    }
}

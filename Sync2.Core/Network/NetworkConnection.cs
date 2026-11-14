using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Sync2.Core.Network
{
    /// <summary>
    /// A temporary, credential-specific connection to a network share (<c>\\server\share</c>) made with
    /// WNetAddConnection2 and released on dispose. No drive letter is assigned; paths stay UNC.
    /// </summary>
    public sealed class NetworkConnection : IDisposable
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private sealed class NetResource
        {
            public int Scope;
            public int Type;
            public int DisplayType;
            public int Usage;
            public string LocalName;
            public string RemoteName;
            public string Comment;
            public string Provider;
        }

        private const int ResourceTypeDisk = 1;

        private static readonly Regex ShareRoot = new Regex(@"^\\\\(?<server>[^\\]+)\\(?<share>[^\\]+)", RegexOptions.CultureInvariant);

        [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
        private static extern int WNetAddConnection2(NetResource netResource, string password, string userName, int flags);

        [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
        private static extern int WNetCancelConnection2(string name, int flags, bool force);

        private readonly string _remoteName;
        private bool _connected;

        private NetworkConnection(string remoteName)
        {
            _remoteName = remoteName;
            _connected = true;
        }

        public static bool IsUncPath(string path)
        {
            return !string.IsNullOrEmpty(path)
                   && path.StartsWith(@"\\", StringComparison.Ordinal)
                   && !path.StartsWith(@"\\?\", StringComparison.Ordinal)
                   && !path.StartsWith(@"\\.\", StringComparison.Ordinal);
        }

        /// <summary>Returns <c>\\server\share</c> for a UNC path, otherwise null.</summary>
        public static string GetShareRoot(string path)
        {
            if (!IsUncPath(path))
                return null;

            Match match = ShareRoot.Match(path);
            return match.Success ? @"\\" + match.Groups["server"].Value + @"\" + match.Groups["share"].Value : null;
        }

        /// <exception cref="IOException">Windows refused the connection (message contains the Win32 reason).</exception>
        public static NetworkConnection Connect(string path, string userName, string password)
        {
            string root = GetShareRoot(path);
            if (root == null)
                throw new ArgumentException("Not a network (UNC) path: " + path, nameof(path));

            NetResource resource = new NetResource();
            resource.Type = ResourceTypeDisk;
            resource.RemoteName = root;

            int result = WNetAddConnection2(resource, password, userName, 0);
            if (result != 0)
                throw new IOException("Could not connect to " + root + " as " + userName + ": " + new Win32Exception(result).Message);

            return new NetworkConnection(root);
        }

        public void Dispose()
        {
            if (_connected)
            {
                _connected = false;
                WNetCancelConnection2(_remoteName, 0, false);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using Sync2.Core.Network;
using Sync2.Core.Profiles;

namespace Sync2.Core.Engine
{
    /// <summary>Opens the network logins a profile defines (if any) for the duration of an operation.</summary>
    public sealed class NetworkSession : IDisposable
    {
        private readonly List<NetworkConnection> _connections = new List<NetworkConnection>();

        private NetworkSession()
        {
        }

        public static NetworkSession Open(SyncProfile profile)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));

            NetworkSession session = new NetworkSession();
            try
            {
                session.AddIfConfigured(profile.LeftPath, profile.LeftUser, profile.LeftPasswordProtected);
                session.AddIfConfigured(profile.RightPath, profile.RightUser, profile.RightPasswordProtected);
                return session;
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }

        private void AddIfConfigured(string path, string userName, string protectedPassword)
        {
            if (string.IsNullOrWhiteSpace(userName) || !NetworkConnection.IsUncPath(path))
                return;

            string password = CredentialProtector.Unprotect(protectedPassword);
            _connections.Add(NetworkConnection.Connect(path, userName.Trim(), password));
        }

        public void Dispose()
        {
            foreach (NetworkConnection connection in _connections)
                connection.Dispose();
            _connections.Clear();
        }
    }
}

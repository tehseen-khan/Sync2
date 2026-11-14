using System;
using System.Security.Cryptography;
using System.Text;

namespace Sync2.Core.Network
{
    /// <summary>
    /// Encrypts passwords with Windows DPAPI (current user scope) before they are written to profiles.json.
    /// The result can only be decrypted by the same Windows user on the same PC; a copied profile file therefore
    /// does not leak the password, but it also needs the password to be entered again on another machine.
    /// </summary>
    public static class CredentialProtector
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Sync2.profile.v1");

        /// <returns>Base64 text, or an empty string for an empty password.</returns>
        public static string Protect(string plainText)
        {
            if (string.IsNullOrEmpty(plainText))
                return string.Empty;

            byte[] cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(plainText), Entropy, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(cipher);
        }

        /// <exception cref="InvalidOperationException">The text was not protected by this Windows user.</exception>
        public static string Unprotect(string protectedText)
        {
            if (string.IsNullOrEmpty(protectedText))
                return string.Empty;

            try
            {
                byte[] plain = ProtectedData.Unprotect(Convert.FromBase64String(protectedText), Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plain);
            }
            catch (CryptographicException ex)
            {
                throw new InvalidOperationException(
                    "The stored password cannot be decrypted. It was saved by another Windows user or on another PC; "
                    + "open the profile and enter the password again.", ex);
            }
            catch (FormatException ex)
            {
                throw new InvalidOperationException("The stored password is damaged; enter it again in the profile.", ex);
            }
        }
    }
}

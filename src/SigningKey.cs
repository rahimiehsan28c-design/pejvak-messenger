using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Hallway
{
    /// The publisher's signing key, kept in a file that only opens with a password. The password is only used on the
    /// publisher's own PC: other computers check the signature it makes and never see the password.
    static class SigningKey
    {
        public const string FileName = "update-key.enc";
        public const int MinPassword = 16;
        const int Rounds = 600000;

        /// Locks a private key (RSA, as XML) with a password. Returns the text of the key file.
        public static string Lock(string privateXml, string password, int rounds = Rounds)
        {
            byte[] salt = new byte[16], iv = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) { rng.GetBytes(salt); rng.GetBytes(iv); }
            byte[] encKey, macKey, data;
            Derive(password, salt, rounds, out encKey, out macKey);
            using (var aes = Aes.Create())
            using (var e = aes.CreateEncryptor(encKey, iv))
            {
                var plain = Encoding.UTF8.GetBytes(privateXml);
                data = e.TransformFinalBlock(plain, 0, plain.Length);
            }
            return Json.Write(new Dictionary<string, object>
            {
                { "about", "Pejvak Messenger update signing key, locked with a password" }, { "public", PublicOf(privateXml) }, { "rounds", rounds },
                { "salt", Convert.ToBase64String(salt) }, { "iv", Convert.ToBase64String(iv) }, { "data", Convert.ToBase64String(data) },
                { "mac", Convert.ToBase64String(Mac(macKey, salt, iv, data)) }
            });
        }

        /// The private key, or null when the password is wrong. Throws if the file is damaged.
        public static string Unlock(string fileText, string password)
        {
            Dictionary<string, object> d;
            byte[] salt, iv, data, mac;
            long rounds;
            try
            {
                d = Json.Read(fileText);
                salt = Bytes(d, "salt"); iv = Bytes(d, "iv"); data = Bytes(d, "data"); mac = Bytes(d, "mac");
                rounds = Json.Long(d, "rounds", 0);
            }
            catch (Exception) { throw new InvalidDataException("The key file is damaged."); }
            if (rounds < 1 || rounds > 100000000 || iv.Length != 16 || salt.Length < 8 || mac.Length != 32) throw new InvalidDataException("The key file is damaged.");
            byte[] encKey, macKey;
            Derive(password, salt, (int)rounds, out encKey, out macKey);
            var real = Mac(macKey, salt, iv, data);
            int diff = 0;
            for (int i = 0; i < 32; i++) diff |= real[i] ^ mac[i];
            if (diff != 0) return null;
            using (var aes = Aes.Create())
            using (var x = aes.CreateDecryptor(encKey, iv)) return Encoding.UTF8.GetString(x.TransformFinalBlock(data, 0, data.Length));
        }

        static byte[] Bytes(Dictionary<string, object> d, string name) { return Convert.FromBase64String(Json.Str(d, name)); }

        static void Derive(string password, byte[] salt, int rounds, out byte[] encKey, out byte[] macKey)
        {
            using (var k = new Rfc2898DeriveBytes(Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormC)), salt, rounds, HashAlgorithmName.SHA256))
            {
                encKey = k.GetBytes(32);
                macKey = k.GetBytes(32);
            }
        }

        static byte[] Mac(byte[] key, byte[] salt, byte[] iv, byte[] data)
        {
            using (var h = new HMACSHA256(key)) return h.ComputeHash(salt.Concat(iv).Concat(data).ToArray());
        }

        /// The public half, as in UpdateKey.Public.
        public static string PublicOf(string privateXml)
        {
            using (var rsa = Open(privateXml)) return Convert.ToBase64String(rsa.ExportParameters(false).Modulus);
        }

        public static string PublicIn(string fileText)
        {
            try { return Json.Str(Json.Read(fileText), "public"); } catch { return null; }
        }

        public static string Sign(string privateXml, string text)
        {
            using (var rsa = Open(privateXml))
                return Convert.ToBase64String(rsa.SignData(Encoding.UTF8.GetBytes(text), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        }

        public static string Create()
        {
            using (var rsa = new RSACryptoServiceProvider(3072) { PersistKeyInCsp = false }) return rsa.ToXmlString(true);
        }

        static RSACryptoServiceProvider Open(string privateXml)
        {
            var rsa = new RSACryptoServiceProvider { PersistKeyInCsp = false };
            rsa.FromXmlString(privateXml);
            return rsa;
        }

        /// The key file for a release folder: in that folder or one of the three above it (out\release is inside the project).
        public static string Find(string releaseFolder)
        {
            var d = new DirectoryInfo(releaseFolder);
            for (int i = 0; i < 4 && d != null; i++, d = d.Parent)
            {
                var p = Path.Combine(d.FullName, FileName);
                if (File.Exists(p)) return p;
            }
            return null;
        }
    }
}

using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Steamnt
{
    /// <summary>Registro sencillo en steamnt.log, junto al ejecutable. Nunca lanza excepciones.</summary>
    public static class Log
    {
        private const long MaxBytes = 512 * 1024;
        private static readonly object Sync = new object();
        private static readonly Regex Secrets = new Regex(@"((?:key|access_token|token)=)[^&\s""]+", RegexOptions.IgnoreCase);

        public static string FilePath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "steamnt.log"); }
        }

        public static void Info(string text) { Write("INFO ", text); }

        public static void Error(string where, Exception ex) { Write("ERROR", where + ": " + ex); }

        private static void Write(string level, string text)
        {
            try
            {
                text = Secrets.Replace(text, "$1***");
                lock (Sync)
                {
                    var fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > MaxBytes)
                    {
                        string old = FilePath + ".old";
                        File.Delete(old);
                        File.Move(FilePath, old);
                    }
                    File.AppendAllText(FilePath, string.Format("{0:yyyy-MM-dd HH:mm:ss} {1} {2}\r\n", DateTime.Now, level, text), Encoding.UTF8);
                }
            }
            catch { /* sin registro no hay dónde avisar */ }
        }
    }
}
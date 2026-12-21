using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Steamnt.Tests
{
    /// <summary>Marca un método estático como prueba.</summary>
    [AttributeUsage(AttributeTargets.Method)]
    internal sealed class TestAttribute : Attribute { }

    internal static class Assert
    {
        public static void True(bool ok, string what) { if (!ok) throw new Exception(what); }

        public static void Equal<T>(T expected, T actual)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new Exception("Se esperaba <" + expected + "> y salió <" + actual + ">");
        }

        public static void Throws(string part, Action a)
        {
            try { a(); }
            catch (Exception ex)
            {
                if (ex.Message.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0) return;
                throw new Exception("Error distinto del esperado: " + ex.Message);
            }
            throw new Exception("Se esperaba un error con: " + part);
        }
    }

    internal static class Runner
    {
        /// <summary>Carpeta temporal propia de estas pruebas; nunca se usan los datos reales.</summary>
        public static readonly string Temp = Path.Combine(Path.GetTempPath(), "steamnt-tests-" + Guid.NewGuid().ToString("N"));

        public static string NewDir(string name)
        {
            string d = Path.Combine(Temp, name + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            Directory.CreateDirectory(d);
            return d;
        }

        [STAThread]
        private static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            Directory.CreateDirectory(Temp);
            int ok = 0, bad = 0;
            var tests = Assembly.GetExecutingAssembly().GetTypes()
                .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                .Where(m => m.GetCustomAttributes(typeof(TestAttribute), false).Length > 0)
                .Where(m => args.Length == 0 || (m.DeclaringType.Name + "." + m.Name).IndexOf(args[0], StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(m => m.DeclaringType.Name + "." + m.Name);
            foreach (var m in tests)
            {
                string name = m.DeclaringType.Name + "." + m.Name;
                try { m.Invoke(null, null); ok++; Console.WriteLine("  ok     " + name); }
                catch (TargetInvocationException ex) { bad++; Console.WriteLine("  FALLO  " + name + ": " + ex.InnerException.Message + "\n" + ex.InnerException.StackTrace); }
            }
            try
            {
                foreach (string f in Directory.GetFiles(Temp, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(Temp, true);
            }
            catch (IOException) { }
            Console.WriteLine(ok + " correctas, " + bad + " fallidas");
            return bad == 0 ? 0 : 1;
        }
    }
}
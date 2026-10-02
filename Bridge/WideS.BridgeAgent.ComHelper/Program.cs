using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace WideS.BridgeAgent.ComHelper
{
    /// <summary>
    /// Использование:
    ///   WideS.ComHelper.x64.exe probe        — создать V83.COMConnector и сразу освободить;
    ///   WideS.ComHelper.x64.exe extensions   — в stdin строка соединения (UTF-8), в stdout JSON со списком расширений.
    /// Ответ всегда одним JSON-объектом в UTF-8: {"ok":true,...} или {"ok":false,"error":"..."}.
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            var command = args.Length > 0 ? args[0].ToLowerInvariant() : "probe";
            var bitness = Environment.Is64BitProcess ? "x64" : "x86";
            object connector = null;
            object connection = null;
            try
            {
                var type = Type.GetTypeFromProgID("V83.COMConnector", false);
                if (type == null)
                    return Write(Fail($"V83.COMConnector не зарегистрирован для {bitness}.", bitness));

                connector = Activator.CreateInstance(type);
                if (command == "probe")
                    return Write(new Json().Bool("ok", true).Str("bitness", bitness).ToString());

                if (command != "extensions" && command != "configinfo")
                    return Write(Fail("Неизвестная команда: " + command, bitness));

                var connectionString = ReadStdin().Trim();
                if (connectionString.Length == 0)
                    return Write(Fail("Не передана строка соединения.", bitness));

                dynamic c = connector;
                connection = c.Connect(connectionString);
                dynamic conn = connection;
                if (command == "configinfo")
                {
                    dynamic md = conn.Metadata;
                    var info = new Json().Bool("ok", true).Str("bitness", bitness)
                        .Str("name", Try(() => (string)md.Name))
                        .Str("synonym", Try(() => (string)md.Synonym))
                        .Str("version", Try(() => (string)md.Version))
                        .Str("vendor", Try(() => (string)md.Vendor));
                    Release(md);
                    return Write(info.ToString());
                }
                dynamic list = conn.ConfigurationExtensions.Get();
                int count = list.Count();
                var items = new List<string>();
                for (var i = 0; i < count; i++)
                {
                    dynamic ext = list.Get(i);
                    var j = new Json()
                        .Str("name", Try(() => (string)ext.Name))
                        .Str("synonym", Try(() => (string)conn.String(ext.Synonym)))
                        .Str("version", Try(() => (string)ext.Version))
                        .Raw("prefix", "null") // в объекте РасширениеКонфигурации префикса нет; появится, когда будем читать метаданные расширения
                        .Raw("active", BoolOrNull(() => (bool)ext.Active))
                        .Raw("safeMode", SafeMode(() => (object)ext.SafeMode))
                        .Raw("unsafeActionProtection", BoolOrNull(() => (bool)ext.UnsafeActionProtection.UnsafeOperationWarnings))
                        .Str("purpose", Try(() => (string)conn.String(ext.Purpose)))
                        .Str("scope", Try(() => (string)conn.String(ext.Scope)))
                        .Str("uuid", Try(() => (string)conn.String(ext.UUID)));
                    items.Add(j.ToString());
                    Release(ext);
                }
                Release(list);
                return Write(new Json().Bool("ok", true).Str("bitness", bitness).Raw("extensions", "[" + string.Join(",", items) + "]").ToString());
            }
            catch (Exception ex)
            {
                var inner = ex is System.Reflection.TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                return Write(Fail(inner.Message, bitness));
            }
            finally
            {
                Release(connection);
                Release(connector);
            }
        }

        private static string Fail(string error, string bitness) =>
            new Json().Bool("ok", false).Str("bitness", bitness).Str("error", error).ToString();

        private static string Try(Func<string> f)
        {
            try { return f(); } catch { return null; }
        }

        private static string BoolOrNull(Func<bool> f)
        {
            try { return f() ? "true" : "false"; } catch { return "null"; }
        }

        // БезопасныйРежим: Булево или строка (имя профиля безопасности).
        private static string SafeMode(Func<object> f)
        {
            try
            {
                var v = f();
                if (v is bool b) return b ? "true" : "false";
                return v == null ? "null" : Json.Quote(Convert.ToString(v, CultureInfo.InvariantCulture));
            }
            catch { return "null"; }
        }

        private static void Release(object o)
        {
            try { if (o != null && Marshal.IsComObject(o)) Marshal.FinalReleaseComObject(o); } catch { }
        }

        private static string ReadStdin()
        {
            using (var input = Console.OpenStandardInput())
            using (var reader = new StreamReader(input, new UTF8Encoding(false)))
                return reader.ReadToEnd();
        }

        private static int Write(string json)
        {
            var bytes = new UTF8Encoding(false).GetBytes(json);
            using (var output = Console.OpenStandardOutput())
                output.Write(bytes, 0, bytes.Length);
            return 0;
        }
    }

    internal sealed class Json
    {
        private readonly StringBuilder _sb = new StringBuilder("{");

        public Json Str(string name, string value) => Raw(name, value == null ? "null" : Quote(value));
        public Json Bool(string name, bool value) => Raw(name, value ? "true" : "false");

        public Json Raw(string name, string raw)
        {
            if (_sb.Length > 1) _sb.Append(',');
            _sb.Append(Quote(name)).Append(':').Append(raw);
            return this;
        }

        public override string ToString() => _sb.ToString() + "}";

        public static string Quote(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (var ch in s)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4"));
                        else sb.Append(ch);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }
    }
}

using System.Runtime.InteropServices;
using System.Text;

namespace DevCockpit;

/// <summary>
/// Диспетчер учётных данных Windows без внешних программ: запись и удаление общих (generic) записей
/// TERMSRV/адрес, которые mstsc использует для входа. Мгновенно, без консоли и без ожидания ввода.
/// </summary>
internal static class WindowsCredentials
{
    private const uint CredTypeGeneric = 1;
    private const uint CredTypeDomainPassword = 2;
    private const uint CredPersistEnterprise = 3; // как у cmdkey /generic
    private const uint CredPersistLocalMachine = 2; // как у записей, которые сохраняет mstsc

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string? Comment;
        public long LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref NativeCredential credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    public static void Write(string target, string user, string password) =>
        WriteCore(target, CredTypeGeneric, CredPersistEnterprise, user, password);

    private static void WriteCore(string target, uint type, uint persist, string user, string password)
    {
        var blob = Encoding.Unicode.GetBytes(password);
        var buffer = Marshal.AllocHGlobal(Math.Max(1, blob.Length));
        try
        {
            Marshal.Copy(blob, 0, buffer, blob.Length);
            var credential = new NativeCredential
            {
                Type = type,
                TargetName = target,
                UserName = user,
                CredentialBlob = buffer,
                CredentialBlobSize = (uint)blob.Length,
                Persist = persist
            };
            if (!CredWrite(ref credential, 0))
            {
                throw new InvalidOperationException($"Windows не сохранил пароль для {target} (код {Marshal.GetLastWin32Error()}).");
            }
        }
        finally
        {
            for (var i = 0; i < blob.Length; i++) Marshal.WriteByte(buffer, i, 0);
            Array.Clear(blob);
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Удалить общую запись (и, если её не было, — сохранённую самим mstsc). true — что-то удалено.</summary>
    public static bool Delete(string target) =>
        CredDelete(target, CredTypeGeneric, 0) | CredDelete(target, CredTypeDomainPassword, 0);

    /// <summary>
    /// Записи, из которых mstsc берёт вход для адреса: TERMSRV/хост и (для нестандартного порта) TERMSRV/хост:порт.
    /// </summary>
    private static string[] RdpTargets(string host, int port) =>
        port == 3389 ? [$"TERMSRV/{host}"] : [$"TERMSRV/{host}", $"TERMSRV/{host}:{port}"];

    /// <summary>
    /// Вход выбранной карточки во все записи адреса: общую и «пароль домена» (её сохраняет сам mstsc при
    /// «Запомнить меня», и она главнее общей). Иначе mstsc подставляет того, кто входил последним.
    /// </summary>
    public static void WriteRdp(string host, int port, string user, string password)
    {
        foreach (var target in RdpTargets(host, port))
        {
            WriteCore(target, CredTypeGeneric, CredPersistEnterprise, user, password);
            WriteCore(target, CredTypeDomainPassword, CredPersistLocalMachine, user, password);
        }
    }

    /// <summary>Логин, сохранённый в Windows для адреса (пароль не читается), или null.</summary>
    public static string? ReadRdpUser(string host, int port)
    {
        foreach (var target in RdpTargets(host, port))
        {
            foreach (var type in new[] { CredTypeDomainPassword, CredTypeGeneric })
            {
                if (!CredRead(target, type, 0, out var pointer)) continue;
                try
                {
                    var user = Marshal.PtrToStructure<NativeCredential>(pointer).UserName;
                    if (!string.IsNullOrWhiteSpace(user)) return user;
                }
                finally
                {
                    CredFree(pointer);
                }
            }
        }

        return null;
    }

    public static bool DeleteRdp(string host, int port)
    {
        var deleted = false;
        foreach (var target in RdpTargets(host, port)) deleted |= Delete(target);
        return deleted;
    }
}
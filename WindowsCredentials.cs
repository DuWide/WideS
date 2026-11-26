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

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    public static void Write(string target, string user, string password)
    {
        var blob = Encoding.Unicode.GetBytes(password);
        var buffer = Marshal.AllocHGlobal(Math.Max(1, blob.Length));
        try
        {
            Marshal.Copy(blob, 0, buffer, blob.Length);
            var credential = new NativeCredential
            {
                Type = CredTypeGeneric,
                TargetName = target,
                UserName = user,
                CredentialBlob = buffer,
                CredentialBlobSize = (uint)blob.Length,
                Persist = CredPersistEnterprise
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
        CredDelete(target, CredTypeGeneric, 0) || CredDelete(target, CredTypeDomainPassword, 0);
}
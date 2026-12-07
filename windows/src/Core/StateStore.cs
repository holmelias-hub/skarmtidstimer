using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace Skarmtidstimer.Core;

/// <summary>
/// Delade filer i datamappen: nyckeln för HMAC-signaturen (usage.json) och skrivning som tål
/// att flera sessioner (syskons konton) läser samtidigt.
/// Nyckeln är inbyggd + datorns MachineGuid; det stoppar ändringar för hand,
/// men inte någon som kan baklängeskonstruera programmet. Det verkliga skyddet
/// är filrättigheterna (se README).
/// </summary>
internal static class StateStore
{
    private static readonly Lazy<byte[]> Key = new(CreateKey);

    public enum LoadKind { Ok, Missing, Busy, Invalid }

    /// <summary>Nyckel för HMAC-signaturen (inbyggd del + datorns MachineGuid).</summary>
    internal static byte[] MacKey => Key.Value;

    /// <summary>
    /// Skriver en delad fil på plats (kräver bara skrivrätt till filen, inte till mappen).
    /// FileShare.None gör att andra sessioner väntar i stället för att läsa en halv fil.
    /// </summary>
    internal static void WriteShared(string path, byte[] bytes)
    {
        Exception? last = null;
        for (int attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
                fs.SetLength(0);
                fs.Write(bytes);
                fs.Flush(true);
                return;
            }
            catch (IOException ex) when (ex is not FileNotFoundException and not DirectoryNotFoundException)
            {
                last = ex;
                Thread.Sleep(50);
            }
            catch (DirectoryNotFoundException)
            {
                Directory.CreateDirectory(AppPaths.DataDir);
            }
        }
        throw last ?? new IOException("Kunde inte spara " + Path.GetFileName(path));
    }

    /// <summary>Används av installationen (--init-state): skapar usage.json om den saknas eller är trasig.</summary>
    public static void EnsureInitialized() => BudgetStore.EnsureInitialized();

    private static byte[] CreateKey()
    {
        string machine = "";
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var k = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            machine = k?.GetValue("MachineGuid") as string ?? "";
        }
        catch
        {
            // Ingen MachineGuid – använd bara den inbyggda delen.
        }
        return SHA256.HashData(Encoding.UTF8.GetBytes("Skarmtidstimer/state/7f3c9a1e-b2d4-4c55-9e61-0d8a2f6b4c13/" + machine));
    }
}

using System.Diagnostics;
using System.Security.Cryptography;

namespace AudioPanel11;

internal static class AudioHelper
{
    // SHA-256 of the unmodified SoundVolumeView x64 2.53 from nirsoft.net.
    internal const string ExpectedSha256 = "B5AF5BD60F7A29AF8CB4D8A566382B90F0FE07CAC97228D218CB913F3382D647";

    internal static FileStream OpenVerified(string path)
    {
        FileStream stream;
        try { stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); }
        catch (FileNotFoundException) { throw new FileNotFoundException("Falta el auxiliar de audio. Reinstala AudioPanel desde su paquete original.", path); }
        try
        {
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(stream), Convert.FromHexString(ExpectedSha256)))
                throw new InvalidDataException("El auxiliar de audio no coincide con la copia verificada. La operación se ha bloqueado. Reinstala AudioPanel desde su paquete original.");
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    internal static Process Start(params string[] arguments)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "tools", "SoundVolumeView.exe");
        // Deny replacement/writes while checking the file and creating its process.
        using var verified = OpenVerified(path);
        var start = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return Process.Start(start) ?? throw new InvalidOperationException("No se pudo iniciar el auxiliar de audio verificado.");
    }
}

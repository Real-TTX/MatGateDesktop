using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace MatGate.Core.Infrastructure;

/// <summary>Runs /usr/bin/security with arguments (every process of the computer may read them) and a text for its standard input (nobody else does): its exit code and its output.</summary>
internal delegate (int ExitCode, string Output) SecurityTool(IReadOnlyList<string> arguments, string? input);

/// <summary>
/// The Keychain of macOS through /usr/bin/security, the same way as MatDesktop's MatTokenStore (MatDesign src/MatDesktop/Client). <c>security -i</c> takes whole commands from its
/// standard input, so a secret stands in no argument list; reading one hands it over through a pipe.
/// Not through Security.framework (SecItemAdd): an item a program makes itself belongs to the signature of that very build. MatGate is signed ad hoc and has another one after every
/// update, so macOS would ask the person each time (measured on macOS 27.2: the next build gets errSecAuthFailed), also for every secret that is stored already. An item made by
/// <c>security</c> belongs to that tool of the system and stays readable for the programs of this user, as with DPAPI on Windows.
/// </summary>
internal sealed class MacKeychain(SecurityTool security)
{
    /// <summary>The exit code for an item that is not there (errSecItemNotFound, -25300, in its last eight bits).</summary>
    public const int NotFound = 44;

    /// <summary>The longest line <c>security -i</c> reads, its line break included; what follows would be read as another command.</summary>
    public const int LongestLine = 4095;

    /// <summary>In front of a secret that is not plain ASCII (the password of a share with an umlaut): <c>security</c> would print it in hexadecimal digits.</summary>
    public const string EncodedMark = "mat-base64:";

    /// <summary>In place of a secret that is longer than one line (a private SSH key): the number of its parts, which are items of their own (<see cref="PartOf"/>).</summary>
    public const string PartsMark = "mat-parts:";

    /// <summary>So many characters of a secret stand in one part: with the names around it that stays below <see cref="LongestLine"/>.</summary>
    private const int PartLength = 3000;

    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(2); // a locked Keychain asks the person for its password

    /// <summary>The Keychain of this user.</summary>
    public static MacKeychain OfThisUser { get; } = new(Run);

    /// <summary>Stores the secret (adds or replaces it); an <see cref="InvalidOperationException"/> when the Keychain does not take it.</summary>
    public void Save(string service, string account, string secret)
    {
        var isPlain = secret.All(character => character is >= ' ' and <= '~') && !secret.StartsWith(EncodedMark, StringComparison.Ordinal) && !secret.StartsWith(PartsMark, StringComparison.Ordinal);
        var stored = isPlain ? secret : EncodedMark + Convert.ToBase64String(Encoding.UTF8.GetBytes(secret));
        var partsBefore = PartsIn(Find(service, account).Stored);
        var parts = stored.Length > PartLength ? stored.Chunk(PartLength).Select(part => new string(part)).ToList() : [];
        for (var index = 0; index < parts.Count; index++)
        {
            SaveOne(service, PartOf(account, index), parts[index]);
        }

        SaveOne(service, account, parts.Count > 0 ? string.Create(CultureInfo.InvariantCulture, $"{PartsMark}{parts.Count}") : stored);
        DeleteParts(service, account, parts.Count, partsBefore);
    }

    private void SaveOne(string service, string account, string stored)
    {
        var line = $"add-generic-password -U -a {Quote(account)} -s {Quote(service)} -w {Quote(stored)}\n";
        if (Encoding.UTF8.GetByteCount(line) > LongestLine)
        {
            throw new InvalidOperationException("The secret is longer than the Keychain takes in one line");
        }

        var (exitCode, _) = security(["-i"], line);
        if (exitCode != 0 || Find(service, account) != (0, stored))
        {
            throw new InvalidOperationException($"The Keychain did not store the secret ({exitCode})");
        }
    }

    private static string PartOf(string account, int index) => string.Create(CultureInfo.InvariantCulture, $"{account}#{index + 1}");

    private static int PartsIn(string stored) =>
        stored.StartsWith(PartsMark, StringComparison.Ordinal) && int.TryParse(stored.AsSpan(PartsMark.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : 0;

    private void DeleteParts(string service, string account, int from, int to)
    {
        for (var index = from; index < to; index++)
        {
            DeleteOne(service, PartOf(account, index));
        }
    }

    /// <summary>
    /// The secret, null when there is none; an <see cref="InvalidOperationException"/> when the Keychain refuses. One that is only there under the name
    /// <paramref name="oldService"/> of the program before is stored under <paramref name="service"/> and removed there.
    /// </summary>
    public string? Read(string service, string oldService, string account)
    {
        if (ReadOne(service, account) is { } secret)
        {
            return secret;
        }

        if (ReadOne(oldService, account) is not { } old)
        {
            return null;
        }

        try
        {
            Save(service, account, old);
            Delete(oldService, account);
            Log.Info("A secret of the old program's Keychain item was stored under MatGate's");
        }
        catch (InvalidOperationException exception)
        {
            Log.Warning($"A secret of the old program's Keychain item stays there: {exception.Message}"); // and is read from there again
        }

        return old;
    }

    /// <summary>Removes the secret; nothing to remove is fine.</summary>
    public void Delete(string service, string account)
    {
        var parts = PartsIn(Find(service, account).Stored);
        DeleteOne(service, account);
        DeleteParts(service, account, 0, parts);
    }

    private void DeleteOne(string service, string account)
    {
        var (exitCode, _) = security(["delete-generic-password", "-a", account, "-s", service], null);
        if (exitCode is not (0 or NotFound))
        {
            throw new InvalidOperationException($"The Keychain did not remove the secret ({exitCode})");
        }
    }

    private string? ReadOne(string service, string account)
    {
        var (exitCode, stored) = Find(service, account);
        if (exitCode == 0 && PartsIn(stored) is > 0 and var count)
        {
            var whole = new StringBuilder();
            for (var index = 0; index < count; index++)
            {
                var part = Find(service, PartOf(account, index));
                whole.Append(part.ExitCode == 0 ? part.Stored : throw new InvalidOperationException($"A part of the secret is missing ({part.ExitCode})"));
            }

            stored = whole.ToString();
        }

        return exitCode switch
        {
            0 when stored.StartsWith(EncodedMark, StringComparison.Ordinal) => Encoding.UTF8.GetString(Convert.FromBase64String(stored[EncodedMark.Length..])),
            0 => stored.Length == 0 ? null : stored,
            NotFound => null,
            _ => throw new InvalidOperationException($"The Keychain did not hand over the secret ({exitCode})"),
        };
    }

    private (int ExitCode, string Stored) Find(string service, string account)
    {
        var (exitCode, output) = security(["find-generic-password", "-a", account, "-s", service, "-w"], null);
        return (exitCode, output.EndsWith('\n') ? output[..^1] : output); // the line break is the tool's, a space at the end is not
    }

    /// <summary>One word of a command of <c>security -i</c>: in quotes, where a backslash takes the next character as it is.</summary>
    private static string Quote(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static (int ExitCode, string Output) Run(IReadOnlyList<string> arguments, string? input)
    {
        var startInfo = new ProcessStartInfo("/usr/bin/security")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("security could not be started");
            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync(); // read, so that the tool never waits for room
            try
            {
                process.StandardInput.Write(input);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // it has ended already: its exit code says why
            }

            if (!process.WaitForExit(Patience))
            {
                process.Kill();
                throw new InvalidOperationException("The Keychain did not answer");
            }

            return (process.ExitCode, output.GetAwaiter().GetResult());
        }
        catch (Win32Exception exception)
        {
            throw new InvalidOperationException("security could not be started", exception);
        }
    }
}

using Avalonia.Headless.XUnit;
using MatDesktop;
using MatGate.Core.Infrastructure;

namespace MatGate.UiTests;

/// <summary>
/// The take-over of ThixGate (LegacyInstallation with MatDesktop's MatLegacyInstall): ThixGate's names, its data folder moved, a test run never
/// taking anything over, and a secret ThixGate protected read by MatGate. Every place is a folder of the test; nothing real is touched.
/// </summary>
public sealed class LegacyInstallationTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [AvaloniaFact]
    public void The_old_names_are_thixgates()
    {
        Assert.Equal("ThixGate", LegacyInstallation.Names.OldProduct);
        Assert.Equal("MatGate", LegacyInstallation.Names.NewProduct);
        Assert.Equal("info.schmoldt.thixgate", LegacyInstallation.Names.OldBundleId);
        Assert.True(LegacyInstallation.Names.OldProgramFolderOnPath);
    }

    [AvaloniaFact]
    public void ThixGates_data_folder_becomes_matgates()
    {
        var places = MatLegacyPlaces.ForTests(LegacyInstallation.Names, Path.Combine(_data.Folder, "legacy"));
        Directory.CreateDirectory(Path.Combine(places.DataDirectory, "libraries", "0f"));
        File.WriteAllText(Path.Combine(places.DataDirectory, "settings.json"), "{}");
        var target = Path.Combine(_data.Folder, "new-data");

        var legacy = new MatLegacyInstall(LegacyInstallation.Names, target, places);
        Assert.Equal(MatLegacyAdoption.Adopted, legacy.AdoptData(Path.GetFileName(AppPaths.SettingsFile)));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(target, "settings.json")));
        Assert.True(Directory.Exists(Path.Combine(target, "libraries", "0f")));
    }

    [AvaloniaFact]
    public void A_run_with_its_own_data_folder_takes_nothing_over()
    {
        Assert.True(AppPaths.HasOverride);
        Assert.False(LegacyInstallation.AppliesTo(Path.Combine(_data.Folder, "MatGate.exe")));
        Assert.True(LegacyInstallation.TakeOver(Path.Combine(_data.Folder, "MatGate.exe")));
    }

    [AvaloniaFact]
    public void A_secret_thixgate_protected_is_read()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var old = TokenStore.ProtectAsThixGateForTests("geheim", SecretKind.Cloud);
        Assert.Equal("geheim", TokenStore.UnprotectForTests(old, SecretKind.Cloud));
    }
}

using System.Runtime.Versioning;
using Differ.Svn.Abstractions;
using Microsoft.Win32;

namespace Differ.App.Services;

[SupportedOSPlatform("windows")]
public sealed class RegistryTortoiseDiffToolConfigurationStore :
    ITortoiseDiffToolConfigurationStore
{
    private const string RegistryPath = @"Software\TortoiseSVN";
    private const string DiffToolsRegistryPath =
        $@"{RegistryPath}\DiffTools";
    private const string GlobalDiffValueName = "Diff";
    private const string PropertyDiffValueName = "DiffProps";

    public string? ReadGlobal() => ReadViewer(GlobalDiffValueName);
    public void WriteGlobal(string command) => WriteViewer(GlobalDiffValueName, command);
    public void DeleteGlobal() => DeleteViewer(GlobalDiffValueName);

    public string? ReadProperties() => ReadViewer(PropertyDiffValueName);
    public void WriteProperties(string command) => WriteViewer(PropertyDiffValueName, command);
    public void DeleteProperties() => DeleteViewer(PropertyDiffValueName);

    private static string? ReadViewer(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(
            RegistryPath,
            writable: false);
        var value = key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (value is null) return null;
        if (value is not string command || key!.GetValueKind(name) != RegistryValueKind.String)
        {
            throw new InvalidOperationException($"Unsupported registry value type for {name}.");
        }

        return command;
    }

    private static void WriteViewer(string name, string command)
    {
        AppRuntimeProfile.EnsureIntegrationWritable();
        ArgumentNullException.ThrowIfNull(command);

        using var key = Registry.CurrentUser.CreateSubKey(
            RegistryPath,
            writable: true);
        key.SetValue(name, command, RegistryValueKind.String);
    }

    private static void DeleteViewer(string name)
    {
        AppRuntimeProfile.EnsureIntegrationWritable();
        using var key = Registry.CurrentUser.OpenSubKey(
            RegistryPath,
            writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }

    public string? Read(string extension)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(extension);

        using var key = Registry.CurrentUser.OpenSubKey(
            DiffToolsRegistryPath,
            writable: false);
        return key?.GetValue(extension) as string;
    }

    public void Write(string extension, string command)
    {
        AppRuntimeProfile.EnsureIntegrationWritable();
        ArgumentException.ThrowIfNullOrWhiteSpace(extension);
        ArgumentException.ThrowIfNullOrWhiteSpace(command);

        using var key = Registry.CurrentUser.CreateSubKey(
            DiffToolsRegistryPath,
            writable: true);
        key.SetValue(extension, command, RegistryValueKind.String);
    }

    public void Delete(string extension)
    {
        AppRuntimeProfile.EnsureIntegrationWritable();
        ArgumentException.ThrowIfNullOrWhiteSpace(extension);

        using var key = Registry.CurrentUser.OpenSubKey(
            DiffToolsRegistryPath,
            writable: true);
        key?.DeleteValue(extension, throwOnMissingValue: false);
    }
}

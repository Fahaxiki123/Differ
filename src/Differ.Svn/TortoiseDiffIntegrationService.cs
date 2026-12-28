using Differ.Svn.Abstractions;
using Differ.Svn.Models;

namespace Differ.Svn;

public sealed class TortoiseDiffIntegrationService(
    ITortoiseDiffToolConfigurationStore configurationStore,
    ITortoiseDiffToolBackupStore backupStore)
{
    private const int GlobalRegistrationSchemaVersion = 2;
    private const int PropertyRegistrationSchemaVersion = 3;

    public TortoiseDiffIntegrationStatus GetStatus(string executablePath)
    {
        var command = TortoiseDiffToolRegistration.BuildCommand(executablePath);
        var currentGlobal = NormalizeValue(configurationStore.ReadGlobal());
        var currentProperties = NormalizeValue(configurationStore.ReadProperties());
        var propertiesMatch = string.Equals(
            currentProperties,
            TortoiseDiffToolRegistration.BuildPropertyCommand(executablePath),
            StringComparison.Ordinal);
        var globalMatches = string.Equals(
            currentGlobal,
            command,
            StringComparison.Ordinal);
        var extensionOverrideCount =
            TortoiseDiffToolRegistration.SupportedExtensions.Count(
                extension => NormalizeValue(
                    configurationStore.Read(extension)) is not null);
        return new TortoiseDiffIntegrationStatus(
            (globalMatches && extensionOverrideCount == 0 ? 1 : 0)
                + (propertiesMatch ? 1 : 0),
            SupportedCount: 2,
            ExistingOtherToolCount:
                (!globalMatches && currentGlobal is not null ? 1 : 0)
                + (!propertiesMatch && currentProperties is not null ? 1 : 0)
                + extensionOverrideCount,
            backupStore.Load() is { } backup && BelongsTo(backup, executablePath));
    }

    public TortoiseDiffInstallResult Install(string executablePath)
    {
        var command = TortoiseDiffToolRegistration.BuildCommand(executablePath);
        var propertyCommand = TortoiseDiffToolRegistration.BuildPropertyCommand(executablePath);
        var previousBackup = backupStore.LoadForChange();
        var currentGlobal = configurationStore.ReadGlobal();
        var currentProperties = configurationStore.ReadProperties();
        var currentExtensions = ReadCurrentExtensionValues();
        var originalGlobal = previousBackup is { SchemaVersion: >= GlobalRegistrationSchemaVersion }
            && string.Equals(currentGlobal, previousBackup.InstalledCommand, StringComparison.Ordinal)
                ? previousBackup.OriginalGlobalCommand
                : currentGlobal;
        var originalProperties = previousBackup is { SchemaVersion: >= PropertyRegistrationSchemaVersion }
            && string.Equals(currentProperties, previousBackup.InstalledPropertyCommand, StringComparison.Ordinal)
                ? previousBackup.OriginalPropertyCommand
                : currentProperties;
        var originalExtensionValues = BuildOriginalExtensionValues(
            previousBackup,
            currentExtensions);
        var backup = new TortoiseDiffToolBackup
        {
            SchemaVersion = PropertyRegistrationSchemaVersion,
            CreatedUtc = previousBackup?.CreatedUtc ?? DateTimeOffset.UtcNow,
            InstalledCommand = command,
            OriginalGlobalCommand = originalGlobal,
            InstalledPropertyCommand = propertyCommand,
            OriginalPropertyCommand = originalProperties,
            OriginalValues = originalExtensionValues
        };

        backupStore.Save(backup);

        var clearedExtensions = new List<string>();
        var globalChanged = !string.Equals(
            currentGlobal,
            command,
            StringComparison.Ordinal);
        var propertiesChanged = !string.Equals(
            currentProperties,
            propertyCommand,
            StringComparison.Ordinal);
        try
        {
            foreach (var extension in TortoiseDiffToolRegistration
                .SupportedExtensions)
            {
                if (currentExtensions[extension] is null)
                {
                    continue;
                }

                clearedExtensions.Add(extension);
                configurationStore.Delete(extension);
            }

            if (globalChanged)
            {
                configurationStore.WriteGlobal(command);
            }

            if (propertiesChanged)
            {
                configurationStore.WriteProperties(propertyCommand);
            }
        }
        catch
        {
            RollBackExtensions(clearedExtensions, currentExtensions);
            if (globalChanged && string.Equals(configurationStore.ReadGlobal(), command, StringComparison.Ordinal))
            {
                RestoreGlobalValue(currentGlobal);
            }

            if (propertiesChanged && string.Equals(configurationStore.ReadProperties(), propertyCommand, StringComparison.Ordinal))
            {
                RestorePropertyValue(currentProperties);
            }

            RestorePreviousBackup(previousBackup);
            throw;
        }

        return new TortoiseDiffInstallResult(
            WrittenCount: (globalChanged ? 1 : 0) + (propertiesChanged ? 1 : 0),
            BackedUpExistingCount: CountNonEmptyOriginalValues(
                originalGlobal,
                originalProperties,
                originalExtensionValues),
            command,
            ClearedExtensionOverrideCount: clearedExtensions.Count);
    }

    public TortoiseDiffRestoreResult Restore(string? ownerExecutablePath = null)
    {
        var backup = backupStore.LoadForChange();
        if (backup is null || (ownerExecutablePath is not null && !BelongsTo(backup, ownerExecutablePath)))
        {
            return new TortoiseDiffRestoreResult(0, 0, BackupRemoved: false);
        }

        var undo = new Stack<Action>();
        try
        {
            return backup.SchemaVersion >= GlobalRegistrationSchemaVersion
                ? RestoreGlobalRegistration(backup, undo)
                : RestoreLegacyExtensionRegistration(backup, undo);
        }
        catch
        {
            while (undo.TryPop(out var rollback))
            {
                rollback();
            }

            throw;
        }
    }

    private static bool BelongsTo(TortoiseDiffToolBackup backup, string executablePath)
    {
        if (backup.SchemaVersion < PropertyRegistrationSchemaVersion)
        {
            // Older releases used different arguments. Restore still requires an
            // exact match with the recorded command for the individual binding.
            return backup.InstalledCommand.StartsWith(
                $"\"{Path.GetFullPath(executablePath)}\" ", StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(backup.InstalledCommand,
            TortoiseDiffToolRegistration.BuildCommand(executablePath), StringComparison.Ordinal)
            && string.Equals(backup.InstalledPropertyCommand,
                TortoiseDiffToolRegistration.BuildPropertyCommand(executablePath), StringComparison.Ordinal);
    }

    private TortoiseDiffRestoreResult RestoreGlobalRegistration(
        TortoiseDiffToolBackup backup,
        Stack<Action> undo)
    {
        var restoredCount = 0;
        var skippedChangedCount = 0;
        RestoreRegisteredViewer(
            configurationStore.ReadGlobal(),
            backup.InstalledCommand,
            backup.OriginalGlobalCommand,
            RestoreGlobalValue,
            undo,
            ref restoredCount,
            ref skippedChangedCount);
        if (backup.SchemaVersion >= PropertyRegistrationSchemaVersion)
        {
            RestoreRegisteredViewer(
                configurationStore.ReadProperties(),
                backup.InstalledPropertyCommand!,
                backup.OriginalPropertyCommand,
                RestorePropertyValue,
                undo,
                ref restoredCount,
                ref skippedChangedCount);
        }

        foreach (var extension in TortoiseDiffToolRegistration
            .SupportedExtensions)
        {
            if (!backup.OriginalValues.TryGetValue(
                extension,
                out var savedOriginal))
            {
                continue;
            }

            var current = NormalizeValue(configurationStore.Read(extension));
            var original = NormalizeValue(savedOriginal);

            if (current is null)
            {
                if (original is not null)
                {
                    RestoreExtensionValue(extension, original);
                    undo.Push(() => RestoreExtensionValue(extension, current));
                    restoredCount++;
                }

                continue;
            }

            if (!string.Equals(
                current,
                original,
                StringComparison.Ordinal))
            {
                skippedChangedCount++;
            }
        }

        return CompleteRestore(restoredCount, skippedChangedCount);
    }

    private static void RestoreRegisteredViewer(
        string? current,
        string installed,
        string? original,
        Action<string?> restore,
        Stack<Action> undo,
        ref int restoredCount,
        ref int skippedChangedCount)
    {
        if (string.Equals(current, installed, StringComparison.Ordinal))
        {
            restore(original);
            undo.Push(() => restore(current));
            restoredCount++;
            return;
        }

        if (!string.Equals(
            current,
            original,
            StringComparison.Ordinal))
        {
            skippedChangedCount++;
        }
    }

    private TortoiseDiffRestoreResult RestoreLegacyExtensionRegistration(
        TortoiseDiffToolBackup backup,
        Stack<Action> undo)
    {
        var restoredCount = 0;
        var skippedChangedCount = 0;
        foreach (var pair in backup.OriginalValues)
        {
            var current = NormalizeValue(configurationStore.Read(pair.Key));
            var original = NormalizeValue(pair.Value);
            if (!string.Equals(
                current,
                backup.InstalledCommand,
                StringComparison.Ordinal))
            {
                if (!string.Equals(
                    current,
                    original,
                    StringComparison.Ordinal))
                {
                    skippedChangedCount++;
                }

                continue;
            }

            RestoreExtensionValue(pair.Key, original);
            undo.Push(() => RestoreExtensionValue(pair.Key, current));
            restoredCount++;
        }

        return CompleteRestore(restoredCount, skippedChangedCount);
    }

    private TortoiseDiffRestoreResult CompleteRestore(
        int restoredCount,
        int skippedChangedCount)
    {
        var backupRemoved = skippedChangedCount == 0;
        if (backupRemoved)
        {
            backupStore.Delete();
        }

        return new TortoiseDiffRestoreResult(
            restoredCount,
            skippedChangedCount,
            backupRemoved);
    }

    private static Dictionary<string, string?> BuildOriginalExtensionValues(
        TortoiseDiffToolBackup? previousBackup,
        Dictionary<string, string?> currentExtensions)
    {
        var originals = new Dictionary<string, string?>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var extension in TortoiseDiffToolRegistration
            .SupportedExtensions)
        {
            var current = currentExtensions[extension];
            string? previousOriginal = null;
            var hasPreviousOriginal = previousBackup is not null
                && previousBackup.OriginalValues.TryGetValue(
                    extension,
                    out previousOriginal);
            var stillOwnedByPreviousDiffer = previousBackup is not null
                && string.Equals(
                    current,
                    previousBackup.InstalledCommand,
                    StringComparison.Ordinal);

            originals[extension] = stillOwnedByPreviousDiffer
                && hasPreviousOriginal
                    ? NormalizeValue(previousOriginal)
                    : current ?? (
                        previousBackup is
                        { SchemaVersion: >= GlobalRegistrationSchemaVersion }
                        && hasPreviousOriginal
                            ? NormalizeValue(previousOriginal)
                            : null);
        }

        return originals;
    }

    private Dictionary<string, string?> ReadCurrentExtensionValues()
    {
        return TortoiseDiffToolRegistration.SupportedExtensions.ToDictionary(
            extension => extension,
            extension => NormalizeValue(configurationStore.Read(extension)),
            StringComparer.OrdinalIgnoreCase);
    }

    private void RollBackExtensions(
        IEnumerable<string> clearedExtensions,
        Dictionary<string, string?> currentExtensions)
    {
        foreach (var extension in clearedExtensions.Reverse())
        {
            if (NormalizeValue(configurationStore.Read(extension)) is null)
            {
                RestoreExtensionValue(extension, currentExtensions[extension]);
            }
        }
    }

    private void RestorePreviousBackup(TortoiseDiffToolBackup? previousBackup)
    {
        if (previousBackup is null)
        {
            backupStore.Delete();
        }
        else
        {
            backupStore.Save(previousBackup);
        }
    }

    private void RestoreGlobalValue(string? value)
    {
        if (value is null)
        {
            configurationStore.DeleteGlobal();
        }
        else
        {
            configurationStore.WriteGlobal(value);
        }
    }

    private void RestorePropertyValue(string? value)
    {
        if (value is null)
        {
            configurationStore.DeleteProperties();
        }
        else
        {
            configurationStore.WriteProperties(value);
        }
    }

    private void RestoreExtensionValue(string extension, string? value)
    {
        if (value is null)
        {
            configurationStore.Delete(extension);
        }
        else
        {
            configurationStore.Write(extension, value);
        }
    }

    private static int CountNonEmptyOriginalValues(
        string? originalGlobal,
        string? originalProperties,
        IReadOnlyDictionary<string, string?> originalExtensionValues)
    {
        return (string.IsNullOrWhiteSpace(originalGlobal) ? 0 : 1)
            + (string.IsNullOrWhiteSpace(originalProperties) ? 0 : 1)
            + originalExtensionValues.Values.Count(value => value is not null);
    }

    private static string? NormalizeValue(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}

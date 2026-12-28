using Differ.Svn.Models;

namespace Differ.Svn.Abstractions;

public interface ITortoiseDiffToolBackupStore
{
    TortoiseDiffToolBackup? Load();

    // A read-only status query may tolerate a corrupt backup. A binding change must not.
    TortoiseDiffToolBackup? LoadForChange() => Load();

    void Save(TortoiseDiffToolBackup backup);

    void Delete();
}

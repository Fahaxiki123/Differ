namespace Differ.Svn.Abstractions;

public interface ITortoiseDiffToolConfigurationStore
{
    string? ReadGlobal();

    void WriteGlobal(string command);

    void DeleteGlobal();

    string? ReadProperties();

    void WriteProperties(string command);

    void DeleteProperties();

    string? Read(string extension);

    void Write(string extension, string command);

    void Delete(string extension);
}

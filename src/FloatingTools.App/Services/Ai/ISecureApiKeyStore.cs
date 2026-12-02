namespace FloatingTools.App.Services.Ai;

public interface ISecureApiKeyStore
{
    bool HasKey { get; }

    string? Load();

    void Save(string apiKey);

    void Remove();
}

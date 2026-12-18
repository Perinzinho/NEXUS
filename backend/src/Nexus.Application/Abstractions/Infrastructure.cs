namespace Nexus.Application.Abstractions;

public interface IStorageService
{
    string RootPath { get; }
    string GetAbsolutePath(string relativePath);
    string ToRelativePath(string absolutePath);
    void EnsureDirectory(string relativeDirectory);
    Task<string> SaveAsync(string relativePath, byte[] bytes, CancellationToken ct);
    bool Exists(string relativePath);
    long GetSize(string relativePath);
    Task<string> ComputeSha256Async(string absolutePath, CancellationToken ct);
    IReadOnlyList<string> ListFiles(string relativeDirectory, params string[] extensions);
}

/// <summary>Protege tokens OAuth armazenados no banco (AES-256-GCM com chave derivada de variável de ambiente).</summary>
public interface ICredentialProtector
{
    string Protect(string plaintext);
    string Unprotect(string protectedValue);
}

public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string password, string hash);
}

public sealed record IntegrationStatus(string Key, string Name, string Category, bool Configured, string? Notes = null);

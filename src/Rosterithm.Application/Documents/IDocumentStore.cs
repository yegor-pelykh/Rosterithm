namespace Rosterithm.Application.Documents;

public interface IDocumentStore
{
    Task<IDocumentSession> CreateAsync(
        string filePath,
        string collectiveName,
        CancellationToken cancellationToken = default
    );

    Task<IDocumentSession> OpenAsync(string filePath, CancellationToken cancellationToken = default);
}

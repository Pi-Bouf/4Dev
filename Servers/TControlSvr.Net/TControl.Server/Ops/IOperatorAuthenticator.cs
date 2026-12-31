using TControl.Data;

namespace TControl.Server.Ops;

/// <summary>Checks an operator's name and password; the answer is the authority (<c>ManagerClass</c>), 0 = refused.</summary>
public interface IOperatorAuthenticator
{
    Task<int> AuthenticateAsync(string id, string password, CancellationToken ct);
}

/// <summary>C++ <c>TOPLogin</c>. No database means no operator access.</summary>
public sealed class DatabaseOperatorAuthenticator(ControlDatabase? db) : IOperatorAuthenticator
{
    public Task<int> AuthenticateAsync(string id, string password, CancellationToken ct)
        => db is null ? Task.FromResult(0) : db.OpLoginAsync(id, password, ct);
}

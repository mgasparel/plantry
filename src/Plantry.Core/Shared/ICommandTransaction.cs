namespace Plantry.SharedKernel;

/// <summary>Runs one user command. Only a successful result commits its writes.</summary>
public interface ICommandTransaction
{
    Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> execute, CancellationToken ct)
        where T : IResultOutcome;
}

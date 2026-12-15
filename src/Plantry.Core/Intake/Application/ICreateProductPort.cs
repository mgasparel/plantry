namespace Plantry.Intake.Application;

public interface ICreateProductPort
{
    Task<Guid> CreateAsync(string name, Guid? categoryId, Guid defaultUnitId, Guid? defaultLocationId, CancellationToken ct = default);
}

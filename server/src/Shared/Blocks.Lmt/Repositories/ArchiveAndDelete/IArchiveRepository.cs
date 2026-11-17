namespace Blocks.Lmt.Repositories.ArchiveAndDelete
{
    public interface IArchiveRepository
    {
        Task<List<string>> GetDistinctTenantIdsAsync();
    }
}

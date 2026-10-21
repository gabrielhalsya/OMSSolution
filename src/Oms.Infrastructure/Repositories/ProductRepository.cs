using Microsoft.EntityFrameworkCore;
using Oms.Domain.Entities;
using Oms.Domain.Repositories;
using Oms.Infrastructure.Persistence;

namespace Oms.Infrastructure.Repositories;

public class ProductRepository : IProductRepository
{
    private readonly OmsDbContext _context;
    private static readonly SemaphoreSlim InMemoryLock = new(1, 1);

    public ProductRepository(OmsDbContext context)
    {
        _context = context;
    }

    public async Task<Product?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _context.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
    }

    public async Task<Product?> GetByIdForUpdateAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (_context.Database.IsNpgsql())
        {
            return await _context.Products
                .FromSqlInterpolated($"SELECT * FROM \"Products\" WHERE \"Id\" = {id} FOR UPDATE")
                .FirstOrDefaultAsync(cancellationToken);
        }

        return await GetByIdAsync(id, cancellationToken);
    }

    public async Task<IReadOnlyList<Product>> GetByIdsAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken = default)
    {
        var idList = ids.ToList();
        return await _context.Products
            .AsNoTracking()
            .Where(p => idList.Contains(p.Id))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Product>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        return await _context.Products
            .AsNoTracking()
            .OrderBy(p => p.Name)
            .ToListAsync(cancellationToken);
    }

    public async Task AddAsync(Product product, CancellationToken cancellationToken = default)
    {
        await _context.Products.AddAsync(product, cancellationToken);
    }

    public void Update(Product product)
    {
        _context.Products.Update(product);
    }

    public async Task<bool> DeductStockAtomicAsync(Guid productId, int quantity, CancellationToken cancellationToken = default)
    {
        if (_context.Database.IsRelational())
        {
            var now = DateTime.UtcNow;
            var rowsAffected = await _context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"Products\" SET \"StockQuantity\" = \"StockQuantity\" - {quantity}, \"UpdatedAtUtc\" = {now} WHERE \"Id\" = {productId} AND \"StockQuantity\" >= {quantity}",
                cancellationToken);

            return rowsAffected > 0;
        }

        // In-memory atomic fallback for test environments
        await InMemoryLock.WaitAsync(cancellationToken);
        try
        {
            var product = await _context.Products.FindAsync(new object[] { productId }, cancellationToken);
            if (product == null)
                return false;

            await _context.Entry(product).ReloadAsync(cancellationToken);

            if (product.StockQuantity < quantity)
            {
                return false;
            }

            product.DeductStock(quantity);
            await _context.SaveChangesAsync(cancellationToken);
            return true;
        }
        finally
        {
            InMemoryLock.Release();
        }
    }

    public async Task<bool> RestoreStockAtomicAsync(Guid productId, int quantity, CancellationToken cancellationToken = default)
    {
        if (_context.Database.IsRelational())
        {
            var now = DateTime.UtcNow;
            var rowsAffected = await _context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"Products\" SET \"StockQuantity\" = \"StockQuantity\" + {quantity}, \"UpdatedAtUtc\" = {now} WHERE \"Id\" = {productId}",
                cancellationToken);

            return rowsAffected > 0;
        }

        // In-memory fallback
        await InMemoryLock.WaitAsync(cancellationToken);
        try
        {
            var product = await _context.Products.FindAsync(new object[] { productId }, cancellationToken);
            if (product == null) return false;

            await _context.Entry(product).ReloadAsync(cancellationToken);

            product.RestoreStock(quantity);
            await _context.SaveChangesAsync(cancellationToken);
            return true;
        }
        finally
        {
            InMemoryLock.Release();
        }
    }
}

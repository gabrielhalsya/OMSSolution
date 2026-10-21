using Oms.Domain.Exceptions;

namespace Oms.Domain.Entities;

public class Product
{
    public Guid Id { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;
    public decimal Price { get; private set; }
    public int StockQuantity { get; private set; }
    public uint Version { get; set; } // Maps to PostgreSQL xmin system column
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    // EF Core parameterless constructor
    protected Product() { }

    public Product(Guid id, string name, string description, decimal price, int initialStock)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Product name cannot be empty.", nameof(name));
        if (price < 0)
            throw new ArgumentException("Price cannot be negative.", nameof(price));
        if (initialStock < 0)
            throw new ArgumentException("Stock cannot be negative.", nameof(initialStock));

        Id = id == Guid.Empty ? Guid.NewGuid() : id;
        Name = name.Trim();
        Description = description?.Trim() ?? string.Empty;
        Price = price;
        StockQuantity = initialStock;
        CreatedAtUtc = DateTime.UtcNow;
    }

    public void DeductStock(int quantity)
    {
        if (quantity <= 0)
            throw new ArgumentException("Quantity to deduct must be greater than zero.", nameof(quantity));

        if (StockQuantity < quantity)
            throw new InsufficientStockException(Id, quantity, StockQuantity);

        StockQuantity -= quantity;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public void RestoreStock(int quantity)
    {
        if (quantity <= 0)
            throw new ArgumentException("Quantity to restore must be greater than zero.", nameof(quantity));

        StockQuantity += quantity;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public void UpdateStock(int newQuantity)
    {
        if (newQuantity < 0)
            throw new ArgumentException("Stock quantity cannot be negative.", nameof(newQuantity));

        StockQuantity = newQuantity;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public void UpdateDetails(string name, string description, decimal price)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Product name cannot be empty.", nameof(name));
        if (price < 0)
            throw new ArgumentException("Price cannot be negative.", nameof(price));

        Name = name.Trim();
        Description = description?.Trim() ?? string.Empty;
        Price = price;
        UpdatedAtUtc = DateTime.UtcNow;
    }
}

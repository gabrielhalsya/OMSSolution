using Oms.Application.DTOs.Products;

namespace Oms.UI.Web.Services;

public class CartItem
{
    public ProductResponseDto Product { get; set; } = null!;
    public int Quantity { get; set; }
    public decimal TotalPrice => Product.Price * Quantity;
}

public class CartService
{
    private readonly List<CartItem> _items = new();

    public event Action? OnChange;

    public IReadOnlyList<CartItem> Items => _items.AsReadOnly();
    public int TotalItemCount => _items.Sum(i => i.Quantity);
    public decimal TotalAmount => _items.Sum(i => i.TotalPrice);

    public void AddToCart(ProductResponseDto product, int quantity = 1)
    {
        var existing = _items.FirstOrDefault(i => i.Product.Id == product.Id);
        if (existing != null)
        {
            existing.Quantity += quantity;
        }
        else
        {
            _items.Add(new CartItem { Product = product, Quantity = quantity });
        }

        NotifyStateChanged();
    }

    public void UpdateQuantity(Guid productId, int quantity)
    {
        var existing = _items.FirstOrDefault(i => i.Product.Id == productId);
        if (existing != null)
        {
            if (quantity <= 0)
            {
                _items.Remove(existing);
            }
            else
            {
                existing.Quantity = quantity;
            }
            NotifyStateChanged();
        }
    }

    public void RemoveItem(Guid productId)
    {
        _items.RemoveAll(i => i.Product.Id == productId);
        NotifyStateChanged();
    }

    public void Clear()
    {
        _items.Clear();
        NotifyStateChanged();
    }

    private void NotifyStateChanged() => OnChange?.Invoke();
}

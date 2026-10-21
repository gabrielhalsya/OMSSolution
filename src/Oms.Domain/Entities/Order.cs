using Oms.Domain.Enums;
using Oms.Domain.Exceptions;

namespace Oms.Domain.Entities;

public class Order
{
    private readonly List<OrderItem> _items = new();

    public Guid Id { get; private set; }
    public Guid CustomerId { get; private set; }
    public OrderStatus Status { get; private set; }
    public string ShippingAddress { get; private set; } = string.Empty;
    public decimal TotalAmount { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }
    public uint Version { get; set; } // Maps to PostgreSQL xmin system column for optimistic concurrency

    public IReadOnlyCollection<OrderItem> Items => _items.AsReadOnly();

    protected Order() { }

    public Order(Guid id, Guid customerId, string shippingAddress, IEnumerable<OrderItem> items)
    {
        if (customerId == Guid.Empty)
            throw new ArgumentException("Customer ID cannot be empty.", nameof(customerId));
        if (string.IsNullOrWhiteSpace(shippingAddress))
            throw new ArgumentException("Shipping address cannot be empty.", nameof(shippingAddress));

        var itemList = items?.ToList() ?? throw new ArgumentNullException(nameof(items));
        if (itemList.Count == 0)
            throw new ArgumentException("An order must contain at least one item.", nameof(items));

        Id = id == Guid.Empty ? Guid.NewGuid() : id;
        CustomerId = customerId;
        ShippingAddress = shippingAddress.Trim();
        Status = OrderStatus.Pending;
        CreatedAtUtc = DateTime.UtcNow;

        foreach (var item in itemList)
        {
            item.AssignToOrder(Id);
            _items.Add(item);
        }

        TotalAmount = _items.Sum(i => i.TotalPrice);
    }

    /// <summary>
    /// Evaluates whether the order can transition from its current status to the requested status.
    /// State transitions:
    /// Pending   -> Confirmed | Cancelled
    /// Confirmed -> Shipped   | Cancelled
    /// Shipped   -> Delivered
    /// Delivered / Cancelled -> Terminal states (Immutable)
    /// </summary>
    public bool CanTransitionTo(OrderStatus newStatus)
    {
        if (Status == newStatus)
            return false;

        return (Status, newStatus) switch
        {
            (OrderStatus.Pending, OrderStatus.Confirmed) => true,
            (OrderStatus.Pending, OrderStatus.Cancelled) => true,
            (OrderStatus.Confirmed, OrderStatus.Shipped) => true,
            (OrderStatus.Confirmed, OrderStatus.Cancelled) => true,
            (OrderStatus.Shipped, OrderStatus.Delivered) => true,
            _ => false
        };
    }

    /// <summary>
    /// Executes a state transition. Throws InvalidOrderStateTransitionException if illegal.
    /// </summary>
    public void TransitionTo(OrderStatus newStatus)
    {
        if (!CanTransitionTo(newStatus))
        {
            throw new InvalidOrderStateTransitionException(Status.ToString(), newStatus.ToString());
        }

        Status = newStatus;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>
    /// Cancels the order. Permitted only if the order is in Pending or Confirmed status.
    /// </summary>
    public void Cancel()
    {
        if (Status != OrderStatus.Pending && Status != OrderStatus.Confirmed)
        {
            throw new InvalidOrderStateTransitionException(
                Status.ToString(),
                OrderStatus.Cancelled.ToString()
            );
        }

        TransitionTo(OrderStatus.Cancelled);
    }
}

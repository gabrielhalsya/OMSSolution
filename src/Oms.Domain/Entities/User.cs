namespace Oms.Domain.Entities;

public static class Roles
{
    public const string Admin = "Admin";
    public const string Customer = "Customer";
}

public class User
{
    public Guid Id { get; private set; }
    public string Email { get; private set; } = string.Empty;
    public string PasswordHash { get; private set; } = string.Empty;
    public string FullName { get; private set; } = string.Empty;
    public string Role { get; private set; } = Roles.Customer;
    public DateTime CreatedAtUtc { get; private set; }

    protected User() { }

    public User(Guid id, string email, string passwordHash, string fullName, string role)
    {
        if (string.IsNullOrWhiteSpace(email))
            throw new ArgumentException("Email cannot be empty.", nameof(email));
        if (string.IsNullOrWhiteSpace(passwordHash))
            throw new ArgumentException("Password hash cannot be empty.", nameof(passwordHash));
        if (string.IsNullOrWhiteSpace(fullName))
            throw new ArgumentException("Full name cannot be empty.", nameof(fullName));
        if (role != Roles.Admin && role != Roles.Customer)
            throw new ArgumentException($"Invalid role '{role}'. Allowed roles are Admin and Customer.", nameof(role));

        Id = id == Guid.Empty ? Guid.NewGuid() : id;
        Email = email.Trim().ToLowerInvariant();
        PasswordHash = passwordHash;
        FullName = fullName.Trim();
        Role = role;
        CreatedAtUtc = DateTime.UtcNow;
    }
}

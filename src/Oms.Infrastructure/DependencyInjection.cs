using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Oms.Application.Interfaces;
using Oms.Domain.Repositories;
using Oms.Infrastructure.Auth;
using Oms.Infrastructure.Caching;
using Oms.Infrastructure.Locking;
using Oms.Infrastructure.Persistence;
using Oms.Infrastructure.Repositories;
using StackExchange.Redis;

namespace Oms.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var dbProvider = configuration["DatabaseProvider"] ?? "Postgres";

        if (dbProvider.Equals("InMemory", StringComparison.OrdinalIgnoreCase))
        {
            var inMemoryDbName = configuration["InMemoryDbName"] ?? "OmsInMemoryDb";
            services.AddDbContext<OmsDbContext>(options =>
            {
                options.UseInMemoryDatabase(inMemoryDbName);
            });
        }
        else
        {
            // PostgreSQL database configuration
            var postgresConnection = configuration.GetConnectionString("Postgres")
                ?? configuration.GetConnectionString("DefaultConnection")
                ?? "Host=localhost;Port=5432;Database=oms_db;Username=postgres;Password=postgres;";

            services.AddDbContext<OmsDbContext>(options =>
            {
                options.UseNpgsql(postgresConnection, npgsqlOptions =>
                {
                    npgsqlOptions.MigrationsAssembly(typeof(OmsDbContext).Assembly.FullName);
                    npgsqlOptions.EnableRetryOnFailure(
                        maxRetryCount: 5,
                        maxRetryDelay: TimeSpan.FromSeconds(10),
                        errorCodesToAdd: null);
                });
            });
        }

        // Repositories & Unit of Work
        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<IOrderRepository, OrderRepository>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();

        // Auth
        services.Configure<JwtOptions>(opt =>
        {
            configuration.GetSection(JwtOptions.SectionName).Bind(opt);
        });
        services.AddSingleton<IPasswordHasher, BcryptPasswordHasher>();
        services.AddSingleton<IJwtTokenGenerator, JwtTokenGenerator>();

        // Redis & Distributed Locking
        var redisConnection = configuration.GetConnectionString("Redis")
            ?? configuration["Redis:Configuration"]
            ?? "localhost:6379";

        IConnectionMultiplexer? multiplexer = null;
        try
        {
            var configOptions = ConfigurationOptions.Parse(redisConnection);
            configOptions.AbortOnConnectFail = false;
            configOptions.ConnectTimeout = 3000;
            multiplexer = ConnectionMultiplexer.Connect(configOptions);
            services.AddSingleton(multiplexer);
        }
        catch (Exception)
        {
            // Multiplexer can remain null, graceful in-memory lock fallback will be used
        }

        // Distributed Cache (Redis if available, otherwise Memory)
        try
        {
            services.AddStackExchangeRedisCache(options =>
            {
                options.Configuration = redisConnection;
                options.InstanceName = "Oms_";
            });
        }
        catch
        {
            services.AddDistributedMemoryCache();
        }

        services.AddSingleton<IDistributedLockService, RedLockDistributedLockService>();
        services.AddSingleton<IIdempotencyStore, RedisIdempotencyStore>();

        return services;
    }
}

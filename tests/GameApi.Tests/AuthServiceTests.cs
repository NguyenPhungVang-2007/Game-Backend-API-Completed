using System.Reflection;
using GameApi.Data;
using GameApi.DTOs;
using GameApi.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MySqlConnector;

namespace GameApi.Tests;

public sealed class AuthServiceTests
{
    [Fact]
    public async Task RegisterAsync_DuplicateUsernameUniqueConstraint_ReturnsNull()
    {
        await using var db = new ThrowOnSaveChangesDbContext(
            new DbUpdateException("duplicate", CreateMySqlException(MySqlErrorCode.DuplicateKeyEntry, "Duplicate entry")));
        var service = CreateService(db);

        var result = await service.RegisterAsync(new RegisterRequest { Username = "dupuser", Password = "Password123!" });

        Assert.Null(result);
    }

    [Fact]
    public async Task RegisterAsync_OtherDbUpdateException_Throws()
    {
        var expected = new DbUpdateException("db down",
            CreateMySqlException(MySqlErrorCode.UnableToConnectToHost, "Cannot connect"));
        await using var db = new ThrowOnSaveChangesDbContext(expected);
        var service = CreateService(db);

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() =>
            service.RegisterAsync(new RegisterRequest { Username = "user1", Password = "Password123!" }));

        Assert.Same(expected, ex);
    }

    private static MySqlException CreateMySqlException(MySqlErrorCode errorCode, string message)
    {
        var type = typeof(MySqlException);
        foreach (var ctor in type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            var ps = ctor.GetParameters();
            if (ps.Length == 4
                && ps[0].ParameterType == typeof(MySqlErrorCode)
                && ps[1].ParameterType == typeof(string)
                && ps[2].ParameterType == typeof(string)
                && ps[3].ParameterType == typeof(Exception))
            {
                return (MySqlException)ctor.Invoke(new object?[] { errorCode, "HY000", message, null });
            }

            if (ps.Length == 5
                && ps[0].ParameterType == typeof(MySqlErrorCode)
                && ps[1].ParameterType == typeof(string)
                && ps[2].ParameterType == typeof(string)
                && ps[3].ParameterType == typeof(bool)
                && ps[4].ParameterType == typeof(Exception))
            {
                return (MySqlException)ctor.Invoke(new object?[] { errorCode, "HY000", message, false, null });
            }
        }

        throw new InvalidOperationException("No compatible MySqlException constructor found.");
    }



    private static AuthService CreateService(AppDbContext db)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Jwt:Key"] = "test_jwt_key_for_integration_tests_32bytes!" })
            .Build();
        return new AuthService(db, config);
    }

    private sealed class ThrowOnSaveChangesDbContext : AppDbContext
    {
        private readonly DbUpdateException _exception;

        public ThrowOnSaveChangesDbContext(DbUpdateException exception)
            : base(new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase($"authsvc_{Guid.NewGuid():N}")
                .Options)
        {
            _exception = exception;
        }

        public ThrowOnSaveChangesDbContext(DbContextOptions<AppDbContext> options, DbUpdateException exception)
            : base(options)
        {
            _exception = exception;
        }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
            => throw _exception;
    }
}

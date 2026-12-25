using Microsoft.Data.Sqlite;
using Redro.Server.ControlPlane.Services;

namespace Redro.Server.Agent.Tests;

public sealed class AdminAccountRepositoryTests
{
    [Fact]
    public async Task InitialOwner_CanOnlyBeCreatedOnce()
    {
        var databasePath = CreateDatabasePath();
        try
        {
            var repository = new AdminAccountRepository(databasePath);
            await repository.InitializeAsync();

            var first = await repository.CreateInitialOwnerAsync(
                "owner",
                "pbkdf2-test-hash",
                DateTimeOffset.UtcNow);
            var second = await repository.CreateInitialOwnerAsync(
                "attacker",
                "another-test-hash",
                DateTimeOffset.UtcNow);

            Assert.True(first);
            Assert.False(second);

            var owner = await repository.FindByUsernameAsync("OWNER");
            Assert.NotNull(owner);
            Assert.Equal("Owner", owner.Role);
            Assert.Equal("pbkdf2-test-hash", owner.PasswordHash);
            Assert.Null(await repository.FindByUsernameAsync("attacker"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteDatabaseDirectory(databasePath);
        }
    }

    [Fact]
    public async Task Usernames_AreCaseInsensitiveAndDuplicateCreationIsRejected()
    {
        var databasePath = CreateDatabasePath();
        try
        {
            var repository = new AdminAccountRepository(databasePath);
            await repository.InitializeAsync();

            var created = await repository.CreateAsync(
                Guid.NewGuid().ToString("N"),
                "Support.User",
                "hashed-password",
                "Operator",
                DateTimeOffset.UtcNow);
            var duplicate = await repository.CreateAsync(
                Guid.NewGuid().ToString("N"),
                "support.user",
                "another-hash",
                "Viewer",
                DateTimeOffset.UtcNow);

            Assert.True(created);
            Assert.False(duplicate);

            var account = await repository.FindByUsernameAsync("SUPPORT.USER");
            Assert.NotNull(account);
            Assert.Equal("Operator", account.Role);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteDatabaseDirectory(databasePath);
        }
    }

    [Fact]
    public async Task Owner_CannotBeDisabled_ButOtherAccountsCan()
    {
        var databasePath = CreateDatabasePath();
        try
        {
            var repository = new AdminAccountRepository(databasePath);
            await repository.InitializeAsync();
            await repository.CreateInitialOwnerAsync(
                "owner",
                "owner-hash",
                DateTimeOffset.UtcNow);

            var owner = await repository.FindByUsernameAsync("owner");
            Assert.NotNull(owner);

            var operatorId = Guid.NewGuid().ToString("N");
            Assert.True(await repository.CreateAsync(
                operatorId,
                "operator",
                "operator-hash",
                "Operator",
                DateTimeOffset.UtcNow));

            Assert.False(await repository.SetEnabledAsync(owner.UserId, false));
            Assert.True(await repository.SetEnabledAsync(operatorId, false));

            var disabled = await repository.FindByIdAsync(operatorId);
            Assert.NotNull(disabled);
            Assert.False(disabled.IsEnabled);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteDatabaseDirectory(databasePath);
        }
    }

    [Fact]
    public async Task PasswordHash_CanBeUpgradedWithoutChangingAccountRole()
    {
        var databasePath = CreateDatabasePath();
        try
        {
            var repository = new AdminAccountRepository(databasePath);
            await repository.InitializeAsync();
            var userId = Guid.NewGuid().ToString("N");
            Assert.True(await repository.CreateAsync(
                userId,
                "operator",
                "old-password-hash",
                "Operator",
                DateTimeOffset.UtcNow));

            Assert.True(await repository.UpdatePasswordHashAsync(userId, "new-password-hash"));

            var account = await repository.FindByIdAsync(userId);
            Assert.NotNull(account);
            Assert.Equal("new-password-hash", account.PasswordHash);
            Assert.Equal("Operator", account.Role);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteDatabaseDirectory(databasePath);
        }
    }

    private static string CreateDatabasePath()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"redro-admin-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, "admin.db");
    }

    private static void DeleteDatabaseDirectory(string databasePath)
    {
        var directory = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

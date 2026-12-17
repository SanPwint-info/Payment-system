using Microsoft.EntityFrameworkCore;
using PaymentHub.Domain;

namespace PaymentHub.Data;

public class HubDbContext(DbContextOptions<HubDbContext> options) : DbContext(options)
{
    public DbSet<PaymentTransaction> Transactions => Set<PaymentTransaction>();
    public DbSet<SuccessTransaction> SuccessTransactions => Set<SuccessTransaction>();
    public DbSet<BankProvider> BankProviders => Set<BankProvider>();
    public DbSet<AdminUser> AdminUsers => Set<AdminUser>();
    public DbSet<HubApiKey> HubApiKeys => Set<HubApiKey>();
    public DbSet<BankApiKey> BankApiKeys => Set<BankApiKey>();
    public DbSet<KeyAuditLog> KeyAuditLogs => Set<KeyAuditLog>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<BankProvider>(e =>
        {
            e.ToTable("bank_providers");
            e.HasIndex(x => x.Code).IsUnique();
        });

        b.Entity<PaymentTransaction>(e =>
        {
            e.ToTable("temp_transactions");
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
            e.Property(x => x.Amount).HasColumnType("numeric(18,2)");
            e.Property(x => x.Version)
                .IsRowVersion()
                .HasColumnName("xmin")
                .HasColumnType("xid");
            e.HasOne(x => x.BankProvider)
                .WithMany()
                .HasForeignKey(x => x.BankProviderId);
        });

        b.Entity<SuccessTransaction>(e =>
        {
            e.ToTable("success_transactions");
            e.HasIndex(x => x.TransactionId).IsUnique();
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
            e.Property(x => x.Amount).HasColumnType("numeric(18,2)");
            e.HasOne<PaymentTransaction>().WithOne().HasForeignKey<SuccessTransaction>(x => x.TransactionId);
            e.HasOne<BankProvider>().WithMany().HasForeignKey(x => x.BankProviderId);
        });

        b.Entity<HubApiKey>(e =>
        {
            e.ToTable("hub_api_keys");
            e.HasIndex(x => x.KeyHash).IsUnique();
            e.HasOne(x => x.BankProvider).WithMany().HasForeignKey(x => x.BankProviderId);
        });

        b.Entity<BankApiKey>(e =>
        {
            e.ToTable("bank_api_keys");
            e.HasOne(x => x.BankProvider).WithMany().HasForeignKey(x => x.BankProviderId);
        });

        b.Entity<KeyAuditLog>(e =>
        {
            e.ToTable("key_audit_logs");
            e.HasOne(x => x.BankProvider).WithMany().HasForeignKey(x => x.BankProviderId);
        });

        b.Entity<AdminUser>(e =>
        {
            e.ToTable("admin_users");
            e.HasIndex(x => x.Username).IsUnique();
        });
    }
}

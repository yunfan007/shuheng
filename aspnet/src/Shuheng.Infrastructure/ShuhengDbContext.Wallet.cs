using Microsoft.EntityFrameworkCore;
using Shuheng.Domain.Entities;

namespace Shuheng.Infrastructure;

public partial class ShuhengDbContext
{
    public DbSet<WalletAccount> WalletAccounts => Set<WalletAccount>();
    public DbSet<WalletCard> WalletCards => Set<WalletCard>();
    public DbSet<WalletEntry> WalletEntries => Set<WalletEntry>();
    public DbSet<MatterCharge> MatterCharges => Set<MatterCharge>();
    public DbSet<FeeNotice> FeeNotices => Set<FeeNotice>();
    public DbSet<FeeCase> FeeCases => Set<FeeCase>();

    private static void ConfigureWallet(ModelBuilder b)
    {
        b.Entity<WalletAccount>(e =>
        {
            e.HasKey(x => x.MemberId);
            e.Property(x => x.MemberId).ValueGeneratedNever();
            e.HasOne<Member>().WithOne().HasForeignKey<WalletAccount>(x => x.MemberId).OnDelete(DeleteBehavior.Restrict);
            e.ToTable(t => t.HasCheckConstraint("CK_WalletBalance", "BalanceCents >= 0"));
        });
        b.Entity<WalletCard>(e =>
        {
            e.Property(x => x.CardHash).HasMaxLength(64);
            e.Property(x => x.BatchId).HasMaxLength(32);
            e.HasIndex(x => x.CardHash).IsUnique();
            e.HasIndex(x => new { x.BatchId, x.Ordinal }).IsUnique();
            e.HasOne<Member>().WithMany().HasForeignKey(x => x.IssuedById).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Member>().WithMany().HasForeignKey(x => x.RedeemedById).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Member>().WithMany().HasForeignKey(x => x.VoidedById).OnDelete(DeleteBehavior.Restrict);
            e.ToTable(t => t.HasCheckConstraint("CK_WalletCard", "AmountCents > 0 AND (RedeemedAt IS NULL OR VoidedAt IS NULL)"));
        });
        b.Entity<WalletEntry>(e =>
        {
            e.HasOne<WalletAccount>().WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<WalletCard>().WithMany().HasForeignKey(x => x.CardId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Matter>().WithMany().HasForeignKey(x => x.MatterId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.MemberId, x.Id });
            e.HasIndex(x => x.CardId).IsUnique();
            e.HasIndex(x => x.MatterId).IsUnique();
            e.Property(x => x.ReceiptNo).HasMaxLength(40);
            e.ToTable(t => t.HasCheckConstraint("CK_WalletEntry", "BalanceCents >= 0 AND ((AmountCents > 0 AND CardId IS NOT NULL AND MatterId IS NULL) OR (AmountCents < 0 AND CardId IS NULL AND MatterId IS NOT NULL))"));
        });
        b.Entity<MatterCharge>(e =>
        {
            e.HasKey(x => x.MatterId);
            e.Property(x => x.MatterId).ValueGeneratedNever();
            e.HasOne<Matter>().WithOne().HasForeignKey<MatterCharge>(x => x.MatterId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.ReceiptNo).HasMaxLength(40);
            e.HasIndex(x => x.ReceiptNo).IsUnique();
        });

        b.Entity<FeeNotice>(e =>
        {
            e.HasOne<MatterType>().WithMany().HasForeignKey(x => x.TypeId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Member>().WithMany().HasForeignKey(x => x.PublisherId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.TypeId, x.Id });
        });
        b.Entity<FeeCase>(e =>
        {
            e.HasOne<Matter>().WithMany().HasForeignKey(x => x.MatterId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Member>().WithMany().HasForeignKey(x => x.ApplicantId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Member>().WithMany().HasForeignKey(x => x.DecidedById).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Status).HasMaxLength(16).IsConcurrencyToken();
            e.Property(x => x.Voucher).HasMaxLength(64);
            e.HasIndex(x => x.Voucher).IsUnique();
            e.HasIndex(x => new { x.MatterId, x.Status });
            e.HasIndex(x => new { x.ApplicantId, x.DecidedAt });
        });
        // 使用既有状态列做 CAS，避免并发撤销/审批覆盖已经收费的事项或已经拨付的申请，无需改旧表。
        b.Entity<Matter>().Property(x => x.Status).IsConcurrencyToken();
        b.Entity<Matter>().Property(x => x.CurrentStep).IsConcurrencyToken();
        b.Entity<Matter>().Property(x => x.FeeStatus).IsConcurrencyToken();
        b.Entity<Matter>().Property(x => x.FeeAmount).IsConcurrencyToken();
        b.Entity<MatterStep>().Property(x => x.Decision).IsConcurrencyToken();
        b.Entity<FundingRequest>().Property(x => x.Status).IsConcurrencyToken();
    }
}

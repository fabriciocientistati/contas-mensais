using ContasMensais.API.Finance;
using ContasMensais.API.Models;
using ContasMensais.API.Planning;
using ContasMensais.API.Notifications;
using Microsoft.EntityFrameworkCore;

namespace ContasMensais.API.DbContext;

public class AppDbContext(DbContextOptions<AppDbContext> options) : Microsoft.EntityFrameworkCore.DbContext(options)
{
    public DbSet<Conta> Contas => Set<Conta>();
    public DbSet<ReceitaMensal> Receitas => Set<ReceitaMensal>();
    public DbSet<Usuario> Usuarios => Set<Usuario>();
    public DbSet<PrivateSession> Sessions => Set<PrivateSession>();
    public DbSet<AccessProfile> Profiles => Set<AccessProfile>();
    public DbSet<SignupInvitation> Invitations => Set<SignupInvitation>();
    public DbSet<FinancialSpace> FinancialSpaces => Set<FinancialSpace>();
    public DbSet<Membership> Memberships => Set<Membership>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Usuario>().HasIndex(x => x.Email).IsUnique();
        model.Entity<Usuario>().Property(x => x.PasswordHash).IsConcurrencyToken();
        model.Entity<AccessProfile>().HasKey(x => x.UserId);
        model.Entity<AccessProfile>().Property(x => x.Version).IsConcurrencyToken();
        model.Entity<Usuario>().HasOne(x => x.Access).WithOne().HasForeignKey<AccessProfile>(x => x.UserId);
        model.Entity<PrivateSession>().HasOne<Usuario>().WithMany().HasForeignKey(x => x.UserId);
        model.Entity<PrivateSession>().HasIndex(x => x.ExpiresUtc);
        model.Entity<SignupInvitation>().HasKey(x => x.CodeHash);
        model.Entity<SignupInvitation>().HasIndex(x => x.Email).IsUnique();
        model.Entity<SignupInvitation>().HasOne<Usuario>().WithMany().HasForeignKey(x => x.IssuerId);
        var space = model.Entity<FinancialSpace>();
        space.ToTable("FinancialSpaces", t => t.HasCheckConstraint("CK_FinancialSpaces_Identity",
            """
            ("IsHousehold" AND "Id" <> "UserId" AND "Name" IS NOT NULL) OR
            (NOT "IsHousehold" AND "Id" = "UserId" AND "Name" IS NULL)
            """));
        space.HasOne<AccessProfile>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        space.HasIndex(x => new { x.UserId, x.IsHousehold }).IsUnique();
        space.Property(x => x.Name).HasMaxLength(60);
        var member = model.Entity<Membership>();
        member.HasOne<FinancialSpace>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
        member.HasOne<Usuario>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        member.HasIndex(x => new { x.OwnerId, x.Email }).IsUnique();
        member.HasIndex(x => new { x.OwnerId, x.UserId }).IsUnique();
        member.HasIndex(x => x.CodeHash).IsUnique();
        member.Property(x => x.CodeHash).IsConcurrencyToken();
        FinanceModule.Configure(model);
        CategoryLearning.Configure(model);
        PlanningModule.Configure(model);
        MailModel.Configure(model);
        InApp.Configure(model);
        DueSchedule.Configure(model);
    }
}

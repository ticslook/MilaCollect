using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace MilaCollect.Api.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options), IDataProtectionKeyContext
{
    public DbSet<User> Users => Set<User>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Form> Forms => Set<Form>();
    public DbSet<FormVersion> FormVersions => Set<FormVersion>();
    public DbSet<FormMember> FormMembers => Set<FormMember>();
    public DbSet<Invite> Invites => Set<Invite>();
    public DbSet<Response> Responses => Set<Response>();
    public DbSet<MediaFile> MediaFiles => Set<MediaFile>();
    public DbSet<PublicLink> PublicLinks => Set<PublicLink>();
    public DbSet<AdminEvent> AdminEvents => Set<AdminEvent>();

    /// <summary>Chaves do ASP.NET Data Protection (cookies sobrevivem aos reinícios do Render).</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    // Respostas, versões, equipe e convites de pesquisa na lixeira ficam fora das consultas que passam pela pesquisa:
    // é o que se quer (ver o filtro em Form), então o aviso do EF sobre isso fica desligado.
    protected override void OnConfiguring(DbContextOptionsBuilder options) =>
        options.ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning));

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<User>(e =>
        {
            e.HasIndex(x => x.GoogleSubject).IsUnique();
            e.HasIndex(x => x.Email);
            e.Property(x => x.GoogleSubject).HasMaxLength(64);
            e.Property(x => x.Email).HasMaxLength(320);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.PictureUrl).HasMaxLength(1000);
            e.Property(x => x.AppVersion).HasMaxLength(40);
        });

        b.Entity<AdminEvent>(e =>
        {
            e.HasIndex(x => x.CreatedAt);
            e.Property(x => x.Kind).HasMaxLength(40);
            e.Property(x => x.Actor).HasMaxLength(400);
            e.Property(x => x.Target).HasMaxLength(400);
            e.Property(x => x.Detail).HasMaxLength(1000);
        });

        b.Entity<RefreshToken>(e =>
        {
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.FamilyId);
            e.Property(x => x.TokenHash).HasMaxLength(64);
            e.Property(x => x.Client).HasMaxLength(200);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Form>(e =>
        {
            e.HasIndex(x => x.Code).IsUnique();
            e.Property(x => x.DraftJson).HasColumnType("jsonb");
            e.HasIndex(x => new { x.OwnerId, x.ClientFormId }).IsUnique();   // uma pesquisa do app por conta
            e.HasIndex(x => x.Visibility);
            e.HasIndex(x => x.DeletedAt);
            // Pesquisa na lixeira some de listas, busca, download, link público, painel e sincronização.
            // Lixeira, restaurar e limpeza usam IgnoreQueryFilters (ver FormTrash).
            e.HasQueryFilter(x => x.DeletedAt == null);
            e.Property(x => x.ClientFormId).HasMaxLength(100);
            e.Property(x => x.Title).HasMaxLength(300);
            e.Property(x => x.Code).HasMaxLength(16);
            e.Property(x => x.Visibility).HasConversion<string>().HasMaxLength(16);
            e.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<FormVersion>(e =>
        {
            e.HasIndex(x => new { x.FormId, x.Version }).IsUnique();
            e.Property(x => x.DefinitionJson).HasColumnType("jsonb");
            e.HasOne(x => x.Form).WithMany(f => f.Versions).HasForeignKey(x => x.FormId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<FormMember>(e =>
        {
            e.HasKey(x => new { x.FormId, x.UserId });
            e.HasIndex(x => x.UserId);
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(16);
            e.HasOne(x => x.Form).WithMany(f => f.Members).HasForeignKey(x => x.FormId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Invite>(e =>
        {
            e.HasIndex(x => x.Code).IsUnique();
            e.Property(x => x.Code).HasMaxLength(16);
            e.Property(x => x.Email).HasMaxLength(320);
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(16);
            e.HasOne(x => x.Form).WithMany().HasForeignKey(x => x.FormId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Response>(e =>
        {
            e.HasIndex(x => x.ResponseUid).IsUnique();   // sincronização idempotente
            e.HasIndex(x => new { x.FormId, x.UpdatedAt });
            e.HasIndex(x => x.SubmittedById);
            e.Property(x => x.AnswersJson).HasColumnType("jsonb");
            e.Property(x => x.RespondentName).HasMaxLength(200);
            e.Property(x => x.DeviceId).HasMaxLength(64);
            e.Property(x => x.DeviceName).HasMaxLength(100);
            e.Property(x => x.AppVersion).HasMaxLength(40);
            e.Property(x => x.Source).HasConversion<string>().HasMaxLength(16);
            e.HasOne(x => x.Form).WithMany().HasForeignKey(x => x.FormId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<MediaFile>(e =>
        {
            e.HasIndex(x => x.ObjectKey).IsUnique();
            e.HasIndex(x => new { x.ResponseId, x.FileName }).IsUnique();
            e.Property(x => x.FileName).HasMaxLength(200);
            e.Property(x => x.ObjectKey).HasMaxLength(500);
            e.Property(x => x.ContentType).HasMaxLength(100);
            e.HasOne(x => x.Response).WithMany(r => r.Media).HasForeignKey(x => x.ResponseId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<PublicLink>(e =>
        {
            e.HasIndex(x => x.Slug).IsUnique();
            e.HasIndex(x => x.FormId).IsUnique();
            e.Property(x => x.Slug).HasMaxLength(80);
            e.Property(x => x.FinalMessage).HasMaxLength(2000);
            e.HasOne(x => x.Form).WithMany().HasForeignKey(x => x.FormId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

/// <summary>Usado só pelo "dotnet ef" para gerar migrations (não conecta em banco nenhum).</summary>
public class DesignTimeFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=milacollect_design;Username=design")
            .Options);
}

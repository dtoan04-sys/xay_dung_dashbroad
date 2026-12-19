using ExamAnalyticsDashboard.Models;
using Microsoft.EntityFrameworkCore;

namespace ExamAnalyticsDashboard.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    // Existing 8 DbSets (backwards-compatible)
    public DbSet<ClassEntity> Classes => Set<ClassEntity>();
    public DbSet<StudentEntity> Students => Set<StudentEntity>();
    public DbSet<ExamEntity> Exams => Set<ExamEntity>();
    public DbSet<ExamClassEntity> ExamClasses => Set<ExamClassEntity>();
    public DbSet<ExamAssignmentEntity> ExamAssignments => Set<ExamAssignmentEntity>();
    public DbSet<SubmissionEntity> Submissions => Set<SubmissionEntity>();
    public DbSet<SubmissionAnswerEntity> SubmissionAnswers => Set<SubmissionAnswerEntity>();
    public DbSet<ImportBatchEntity> ImportBatches => Set<ImportBatchEntity>();

    // New 7 DbSets for Bộ trắc nghiệm 1.12.0
    public DbSet<QuestionBankEntity> QuestionBanks => Set<QuestionBankEntity>();
    public DbSet<BankQuestionEntity> BankQuestions => Set<BankQuestionEntity>();
    public DbSet<BankQuestionItemEntity> BankQuestionItems => Set<BankQuestionItemEntity>();
    public DbSet<SpecificationEntity> Specifications => Set<SpecificationEntity>();
    public DbSet<ExamMatrixEntity> ExamMatrices => Set<ExamMatrixEntity>();
    public DbSet<SubmissionAnswerItemEntity> SubmissionAnswerItems => Set<SubmissionAnswerItemEntity>();
    public DbSet<InProgressSessionEntity> InProgressSessions => Set<InProgressSessionEntity>();
    public DbSet<AppMetadataEntity> AppMetadata => Set<AppMetadataEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Composite keys (existing)
        modelBuilder.Entity<ExamClassEntity>()
            .HasKey(x => new { x.ExamCode, x.ClassCode });

        modelBuilder.Entity<ExamAssignmentEntity>()
            .HasKey(x => new { x.ExamCode, x.StudentPseudoId });

        // Existing indexes
        modelBuilder.Entity<StudentEntity>()
            .HasIndex(x => x.ClassCode);

        modelBuilder.Entity<ExamEntity>()
            .HasIndex(x => x.BankCode);

        modelBuilder.Entity<SubmissionEntity>()
            .HasIndex(x => new { x.ExamCode, x.ClassCode, x.StudentPseudoId });

        modelBuilder.Entity<SubmissionEntity>()
            .HasIndex(x => new { x.StudentPseudoId, x.SubmittedAt });

        modelBuilder.Entity<SubmissionEntity>()
            .HasIndex(x => new { x.ExamCode, x.StudentPseudoId })
            .IsUnique()
            .HasFilter("is_official = 1")
            .HasDatabaseName("ix_submissions_official_unique");

        modelBuilder.Entity<SubmissionAnswerEntity>()
            .HasIndex(x => new { x.SubmissionCode, x.QuestionCode, x.QuestionVersion })
            .IsUnique();

        modelBuilder.Entity<SubmissionAnswerEntity>()
            .HasIndex(x => new { x.ExamVersionCode, x.QuestionCode, x.QuestionVersion });

        modelBuilder.Entity<SubmissionAnswerEntity>()
            .HasIndex(x => x.BankQuestionIndex);

        // New relationships & indexes for Bộ trắc nghiệm 1.12.0
        modelBuilder.Entity<BankQuestionEntity>(entity =>
        {
            entity.HasOne<QuestionBankEntity>()
                .WithMany()
                .HasForeignKey(x => x.BankCode)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(x => new { x.BankCode, x.QuestionIndex })
                .IsUnique();

            entity.HasIndex(x => new { x.BankCode, x.Topic, x.CognitiveLevel });
        });

        modelBuilder.Entity<BankQuestionItemEntity>(entity =>
        {
            entity.HasOne<BankQuestionEntity>()
                .WithMany()
                .HasForeignKey(x => x.BankQuestionId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(x => new { x.BankQuestionId, x.ItemLabel })
                .IsUnique();
        });

        modelBuilder.Entity<SpecificationEntity>(entity =>
        {
            entity.HasOne<QuestionBankEntity>()
                .WithMany()
                .HasForeignKey(x => x.BankCode)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(x => new { x.BankCode, x.Topic });
        });

        modelBuilder.Entity<ExamMatrixEntity>(entity =>
        {
            entity.HasOne<QuestionBankEntity>()
                .WithMany()
                .HasForeignKey(x => x.BankCode)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasIndex(x => x.BankCode);
            entity.HasIndex(x => x.MatrixName);
        });

        modelBuilder.Entity<SubmissionAnswerItemEntity>(entity =>
        {
            entity.HasOne<SubmissionAnswerEntity>()
                .WithMany()
                .HasForeignKey(x => x.SubmissionAnswerId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(x => new { x.SubmissionAnswerId, x.ItemLabel })
                .IsUnique();
        });

        modelBuilder.Entity<InProgressSessionEntity>(entity =>
        {
            entity.HasIndex(x => new { x.ExamCode, x.ClassCode, x.StudentPseudoId });
            entity.HasIndex(x => x.SubmissionCode);
        });
    }
}

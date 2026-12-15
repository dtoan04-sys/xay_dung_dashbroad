using ExamAnalyticsDashboard.Models;
using Microsoft.EntityFrameworkCore;

namespace ExamAnalyticsDashboard.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<ClassEntity> Classes => Set<ClassEntity>();
    public DbSet<StudentEntity> Students => Set<StudentEntity>();
    public DbSet<ExamEntity> Exams => Set<ExamEntity>();
    public DbSet<ExamClassEntity> ExamClasses => Set<ExamClassEntity>();
    public DbSet<ExamAssignmentEntity> ExamAssignments => Set<ExamAssignmentEntity>();
    public DbSet<SubmissionEntity> Submissions => Set<SubmissionEntity>();
    public DbSet<SubmissionAnswerEntity> SubmissionAnswers => Set<SubmissionAnswerEntity>();
    public DbSet<ImportBatchEntity> ImportBatches => Set<ImportBatchEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ExamClassEntity>()
            .HasKey(x => new { x.ExamCode, x.ClassCode });

        modelBuilder.Entity<ExamAssignmentEntity>()
            .HasKey(x => new { x.ExamCode, x.StudentPseudoId });

        modelBuilder.Entity<SubmissionEntity>()
            .HasIndex(x => new { x.ExamCode, x.ClassCode, x.StudentPseudoId });

        modelBuilder.Entity<SubmissionEntity>()
            .HasIndex(x => new { x.StudentPseudoId, x.SubmittedAt });

        modelBuilder.Entity<SubmissionAnswerEntity>()
            .HasIndex(x => new { x.SubmissionCode, x.QuestionCode, x.QuestionVersion })
            .IsUnique();

        modelBuilder.Entity<SubmissionAnswerEntity>()
            .HasIndex(x => new { x.ExamVersionCode, x.QuestionCode, x.QuestionVersion });
    }
}

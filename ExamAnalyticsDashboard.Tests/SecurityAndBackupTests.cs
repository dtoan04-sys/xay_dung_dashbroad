using System.Reflection;
using ExamAnalyticsDashboard.Controllers;
using ExamAnalyticsDashboard.Data;
using ExamAnalyticsDashboard.Models;
using ExamAnalyticsDashboard.Services;
using ExamAnalyticsDashboard.Tests.TestHelpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;

namespace ExamAnalyticsDashboard.Tests;

public class SecurityAndBackupTests
{
    private const string HmacFingerprintMetadataKey = "hmac_key_fingerprint";

    [Fact]
    public void Pseudonymizer_SameKeyIsDeterministic_AndDifferentKeyProducesDifferentId()
    {
        var tempDir1 = CreateIsolatedTempDir("pseudo_1");
        var tempDir2 = CreateIsolatedTempDir("pseudo_2");

        try
        {
            var paths1 = new AppStoragePaths(tempDir1);
            var pseudo1a = new PseudonymizerService(paths1);
            Assert.True(pseudo1a.KeyWasNewlyCreated);
            Assert.False(pseudo1a.IsKeyUnreadable);
            Assert.False(string.IsNullOrWhiteSpace(pseudo1a.KeyFingerprint));
            Assert.Equal(pseudo1a.KeyFingerprint, pseudo1a.ComputeFingerprint());

            // Second instance pointing at the SAME hmac.key directory
            var pseudo1b = new PseudonymizerService(paths1);
            Assert.False(pseudo1b.KeyWasNewlyCreated);
            Assert.False(pseudo1b.IsKeyUnreadable);
            Assert.Equal(pseudo1a.KeyFingerprint, pseudo1b.KeyFingerprint);

            // Determinism for same class + student code (including casing/whitespace normalization)
            var id1a = pseudo1a.PseudonymizeStudentCode("10A1|HS001");
            var id1b = pseudo1b.PseudonymizeStudentCode("10A1|HS001");
            var id1Normalized = pseudo1b.PseudonymizeStudentCode("  10a1|hs001  ");

            Assert.StartsWith("HS-", id1a);
            Assert.Equal(id1a, id1b);
            Assert.Equal(id1a, id1Normalized);

            // Different key in a separate temp directory -> MUST produce a different HS-... ID
            var paths2 = new AppStoragePaths(tempDir2);
            var pseudo2 = new PseudonymizerService(paths2);
            Assert.True(pseudo2.KeyWasNewlyCreated);
            Assert.False(pseudo2.IsKeyUnreadable);

            var id2 = pseudo2.PseudonymizeStudentCode("10A1|HS001");
            Assert.StartsWith("HS-", id2);
            Assert.NotEqual(id1a, id2);
            Assert.NotEqual(pseudo1a.KeyFingerprint, pseudo2.KeyFingerprint);
        }
        finally
        {
            TryDeleteDir(tempDir1);
            TryDeleteDir(tempDir2);
        }
    }

    [Fact]
    public void Pseudonymizer_UnreadableKeyFile_DoesNotCrashAndPreservesFileUntilRegenerated()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var tempDir = CreateIsolatedTempDir("pseudo_unreadable");
        try
        {
            var paths = new AppStoragePaths(tempDir);
            var corruptBytes = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 0x01, 0x02, 0x03, 0x04 };
            File.WriteAllBytes(paths.HmacKeyPath, corruptBytes);

            // Constructor MUST NOT crash on DPAPI CryptographicException
            var service = new PseudonymizerService(paths);
            Assert.True(service.IsKeyUnreadable);
            Assert.False(service.KeyWasNewlyCreated);
            // Must NOT overwrite unreadable hmac.key on disk automatically
            Assert.Equal(corruptBytes, File.ReadAllBytes(paths.HmacKeyPath));

            // Explicit regeneration (used on full replaceExisting re-key) saves a valid DPAPI key
            service.RegenerateAndSaveKey();
            Assert.False(service.IsKeyUnreadable);
            Assert.False(string.IsNullOrWhiteSpace(service.KeyFingerprint));

            var reloaded = new PseudonymizerService(paths);
            Assert.False(reloaded.IsKeyUnreadable);
            Assert.False(reloaded.KeyWasNewlyCreated);
            Assert.Equal(service.KeyFingerprint, reloaded.KeyFingerprint);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task Import_HmacKeyFingerprintGuard_RejectsMismatchedOrRecreatedKeyOnIncremental_AllowsReplaceExisting()
    {
        using var scope = new TestDatabaseScope();
        var otherKeyDir = CreateIsolatedTempDir("other_hmac_key");

        try
        {
            // Step 1: Initial import seeds app_metadata["hmac_key_fingerprint"]
            string originalPseudoId;
            using (var wb1 = BuildSimpleWorkbook("KT01", "10A1", "HS001", "SUB-01", 8.0))
            using (var db1 = scope.CreateContext())
            {
                var res1 = await scope.CreateImportService(db1)
                    .ImportWorkbookAsync(wb1, "initial.xlsx", replaceExisting: false);
                Assert.True(res1.Success, string.Join(" | ", res1.Errors));

                var storedFp = await db1.AppMetadata
                    .SingleOrDefaultAsync(m => m.Key == HmacFingerprintMetadataKey);
                Assert.NotNull(storedFp);
                Assert.Equal(scope.Pseudonymizer.KeyFingerprint, storedFp!.Value);

                originalPseudoId = (await db1.Students.SingleAsync()).StudentPseudoId;
            }

            // Step 2a: Construct PseudonymizerService with a DIFFERENT key -> incremental import MUST fail
            var otherPaths = new AppStoragePaths(otherKeyDir);
            var differentPseudonymizer = new PseudonymizerService(otherPaths);
            Assert.NotEqual(scope.Pseudonymizer.KeyFingerprint, differentPseudonymizer.KeyFingerprint);

            using (var wb2 = BuildSimpleWorkbook("KT02", "10A1", "HS002", "SUB-02", 9.0))
            using (var db2 = scope.CreateContext())
            {
                var res2 = await scope.CreateImportService(db2, differentPseudonymizer)
                    .ImportWorkbookAsync(wb2, "incremental_wrong_key.xlsx", replaceExisting: false);

                Assert.False(res2.Success);
                Assert.NotEmpty(res2.Errors);
                Assert.Contains(res2.Errors, e =>
                    e.Contains("hmac.key", StringComparison.OrdinalIgnoreCase) ||
                    e.Contains("khóa", StringComparison.OrdinalIgnoreCase));
            }

            // Step 2b: Delete hmac.key so a newly constructed service has KeyWasNewlyCreated == true -> incremental MUST fail
            File.Delete(scope.StoragePaths.HmacKeyPath);
            var recreatedPseudonymizer = new PseudonymizerService(scope.StoragePaths);
            Assert.True(recreatedPseudonymizer.KeyWasNewlyCreated);
            Assert.NotEqual(scope.Pseudonymizer.KeyFingerprint, recreatedPseudonymizer.KeyFingerprint);

            using (var wb3 = BuildSimpleWorkbook("KT02", "10A1", "HS002", "SUB-02", 9.0))
            using (var db3 = scope.CreateContext())
            {
                var res3 = await scope.CreateImportService(db3, recreatedPseudonymizer)
                    .ImportWorkbookAsync(wb3, "incremental_deleted_key.xlsx", replaceExisting: false);

                Assert.False(res3.Success);
                Assert.NotEmpty(res3.Errors);
            }

            // Verify original database remained completely intact after both rejected incremental imports
            using (var verifyIntactDb = scope.CreateContext())
            {
                var students = await verifyIntactDb.Students.ToListAsync();
                var exams = await verifyIntactDb.Exams.ToListAsync();
                var subs = await verifyIntactDb.Submissions.ToListAsync();
                var meta = await verifyIntactDb.AppMetadata.SingleAsync(m => m.Key == HmacFingerprintMetadataKey);

                Assert.Single(students);
                Assert.Equal(originalPseudoId, students[0].StudentPseudoId);
                Assert.Single(exams);
                Assert.Equal("KT01", exams[0].ExamCode);
                Assert.Single(subs);
                Assert.Equal("SUB-01", subs[0].SubmissionCode);
                Assert.Equal(scope.Pseudonymizer.KeyFingerprint, meta.Value);
            }

            // Step 3: Retry with replaceExisting: true -> MUST succeed and update stored fingerprint
            using (var wbReplace = BuildSimpleWorkbook("KT02", "10A1", "HS002", "SUB-02", 9.0))
            using (var dbReplace = scope.CreateContext())
            {
                var resReplace = await scope.CreateImportService(dbReplace, recreatedPseudonymizer)
                    .ImportWorkbookAsync(wbReplace, "replace_rekey.xlsx", replaceExisting: true);

                Assert.True(resReplace.Success, string.Join(" | ", resReplace.Errors));
            }

            using (var verifyReplacedDb = scope.CreateContext())
            {
                var meta = await verifyReplacedDb.AppMetadata.SingleAsync(m => m.Key == HmacFingerprintMetadataKey);
                Assert.Equal(recreatedPseudonymizer.KeyFingerprint, meta.Value);

                var exams = await verifyReplacedDb.Exams.ToListAsync();
                var subs = await verifyReplacedDb.Submissions.ToListAsync();
                var student = await verifyReplacedDb.Students.SingleAsync();

                Assert.Single(exams);
                Assert.Equal("KT02", exams[0].ExamCode);
                Assert.Single(subs);
                Assert.Equal("SUB-02", subs[0].SubmissionCode);
                Assert.Equal(recreatedPseudonymizer.PseudonymizeStudentCode("HS002"), student.StudentPseudoId);
            }
        }
        finally
        {
            TryDeleteDir(otherKeyDir);
        }
    }

    [Fact]
    public async Task Import_HmacKeyFingerprintGuard_LegacyDbWithoutMetadata_RejectsNewlyCreatedKeyOnIncremental()
    {
        using var scope = new TestDatabaseScope();

        // Simulate a legacy DB that already contains students but no app_metadata["hmac_key_fingerprint"] row
        using (var seedDb = scope.CreateContext())
        {
            seedDb.Classes.Add(new ClassEntity { ClassCode = "10A1", ClassName = "Lớp 10A1", SchoolYear = "2025-2026" });
            seedDb.Students.Add(new StudentEntity { StudentPseudoId = "HS-LEGACY000001", ClassCode = "10A1", StudentOrder = 1, IsActive = true });
            await seedDb.SaveChangesAsync();
        }

        // Delete hmac.key so new PseudonymizerService has KeyWasNewlyCreated == true
        File.Delete(scope.StoragePaths.HmacKeyPath);
        var freshKeyService = new PseudonymizerService(scope.StoragePaths);
        Assert.True(freshKeyService.KeyWasNewlyCreated);

        using (var wb = BuildSimpleWorkbook("KT-INC", "10A1", "HS002", "SUB-INC", 7.5))
        using (var db = scope.CreateContext())
        {
            var res = await scope.CreateImportService(db, freshKeyService)
                .ImportWorkbookAsync(wb, "legacy_missing_key.xlsx", replaceExisting: false);

            Assert.False(res.Success);
            Assert.NotEmpty(res.Errors);
        }

        using (var verifyDb = scope.CreateContext())
        {
            var students = await verifyDb.Students.ToListAsync();
            Assert.Single(students);
            Assert.Equal("HS-LEGACY000001", students[0].StudentPseudoId);
            Assert.Empty(await verifyDb.Submissions.ToListAsync());
        }
    }

    [Fact]
    public void AppLockService_Pbkdf2SetupUnlockWrongPasscode_AndFiveFailuresTriggerCooldown()
    {
        var tempDir = CreateIsolatedTempDir("applock");
        try
        {
            var paths = new AppStoragePaths(tempDir);
            var lockService = new AppLockService(paths);

            Assert.False(lockService.GetState().IsConfigured);
            Assert.True(lockService.RequiresLockScreen(new DefaultHttpContext()));

            // 1. PBKDF2 setup succeeds and does NOT store plaintext passcode
            var setupCtx = new DefaultHttpContext();
            var setupResult = lockService.SetupPasscode(setupCtx, "Cô Minh Anh", "246810", "246810");
            Assert.True(setupResult.Success, setupResult.ErrorMessage);
            Assert.True(File.Exists(lockService.ConfigFilePath));

            var configJson = File.ReadAllText(lockService.ConfigFilePath);
            Assert.DoesNotContain("246810", configJson, StringComparison.Ordinal);
            Assert.Contains("PasscodeHashBase64", configJson, StringComparison.Ordinal);
            Assert.Contains("SaltBase64", configJson, StringComparison.Ordinal);

            var state = lockService.GetState();
            Assert.True(state.IsConfigured);
            Assert.True(state.IsEnabled);
            Assert.Equal("Cô Minh Anh", state.DisplayName);

            // Unauthenticated context still requires lock screen
            Assert.True(lockService.RequiresLockScreen(new DefaultHttpContext()));

            // 2. Correct passcode unlocks and sets HttpOnly unlock cookie
            var okCtx = new DefaultHttpContext();
            var okResult = lockService.TryUnlock(okCtx, "246810");
            Assert.True(okResult.Success, okResult.ErrorMessage);
            Assert.Null(okResult.RetryAfterSeconds);
            Assert.Contains(
                AppLockService.UnlockCookieName,
                okCtx.Response.Headers.SetCookie.ToString(),
                StringComparison.Ordinal);

            // Re-instantiating from disk preserves PBKDF2 hash & still accepts correct passcode
            var reloadedLock = new AppLockService(paths);
            Assert.True(reloadedLock.TryUnlock(new DefaultHttpContext(), "246810").Success);

            // 3. Wrong passcodes rejected; 5 consecutive wrong attempts triggers cooldown (RetryAfterSeconds > 0)
            for (int attempt = 1; attempt <= 4; attempt++)
            {
                var failRes = reloadedLock.TryUnlock(new DefaultHttpContext(), "000000");
                Assert.False(failRes.Success);
                Assert.False(string.IsNullOrWhiteSpace(failRes.ErrorMessage));
                Assert.Null(failRes.RetryAfterSeconds);
            }

            var fifthFail = reloadedLock.TryUnlock(new DefaultHttpContext(), "000000");
            Assert.False(fifthFail.Success);
            Assert.NotNull(fifthFail.RetryAfterSeconds);
            Assert.True(fifthFail.RetryAfterSeconds!.Value > 0);

            // Immediate retry during cooldown MUST remain blocked even with the correct passcode
            var blockedDuringCooldown = reloadedLock.TryUnlock(new DefaultHttpContext(), "246810");
            Assert.False(blockedDuringCooldown.Success);
            Assert.NotNull(blockedDuringCooldown.RetryAfterSeconds);
            Assert.True(blockedDuringCooldown.RetryAfterSeconds!.Value > 0);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task SqliteBackupService_BackupMutateRestore_RestoresOriginalStudentOrderAndCreatesPreRestoreBackup()
    {
        using var scope = new FileDatabaseScope();
        var backupService = scope.CreateBackupService();

        // 1. Seed initial state (StudentOrder = 7)
        using (var db = scope.CreateContext())
        {
            db.Classes.Add(new ClassEntity { ClassCode = "10A1", ClassName = "Lớp 10A1", SchoolYear = "2025-2026" });
            db.Students.Add(new StudentEntity
            {
                StudentPseudoId = "HS-RESTORE001",
                ClassCode = "10A1",
                StudentOrder = 7,
                IsActive = true
            });
            await db.SaveChangesAsync();
        }

        // 2. Create backup
        var backupPath = backupService.CreateBackup();
        Assert.True(File.Exists(backupPath));

        // 3. Mutate live DB (StudentOrder 7 -> 99, plus an extra student)
        using (var mutateDb = scope.CreateContext())
        {
            var student = await mutateDb.Students.SingleAsync(s => s.StudentPseudoId == "HS-RESTORE001");
            student.StudentOrder = 99;
            mutateDb.Students.Add(new StudentEntity
            {
                StudentPseudoId = "HS-MUTATED999",
                ClassCode = "10A1",
                StudentOrder = 50,
                IsActive = true
            });
            await mutateDb.SaveChangesAsync();
        }

        using (var checkMutatedDb = scope.CreateContext())
        {
            Assert.Equal(2, await checkMutatedDb.Students.CountAsync());
            var mutated = await checkMutatedDb.Students.SingleAsync(s => s.StudentPseudoId == "HS-RESTORE001");
            Assert.Equal(99, mutated.StudentOrder);
        }

        // 4. Restore backup
        var restored = backupService.RestoreBackup(Path.GetFileName(backupPath));
        Assert.True(restored);

        // 5. Live DB MUST be restored to original StudentOrder = 7 (extra student gone)
        using (var verifyDb = scope.CreateContext())
        {
            var students = await verifyDb.Students.ToListAsync();
            Assert.Single(students);
            Assert.Equal("HS-RESTORE001", students[0].StudentPseudoId);
            Assert.Equal(7, students[0].StudentOrder);
        }

        // 6. Safety backup analytics_pre_restore_*.db MUST be created automatically containing pre-restore state
        var preRestoreFiles = Directory.GetFiles(scope.StoragePaths.BackupDirectory, "analytics_pre_restore_*.db");
        var safetyBackupPath = Assert.Single(preRestoreFiles);

        var safetyOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={safetyBackupPath};Mode=ReadOnly")
            .Options;
        using (var safetyDb = new AppDbContext(safetyOptions))
        {
            var preRestoreStudent = await safetyDb.Students.SingleAsync(s => s.StudentPseudoId == "HS-RESTORE001");
            Assert.Equal(99, preRestoreStudent.StudentOrder);
        }
    }

    [Fact]
    public async Task SqliteBackupService_RestoreCorruptedOrInvalidSchemaFile_ThrowsInvalidOperationExceptionAndPreservesLiveDb()
    {
        using var scope = new FileDatabaseScope();
        var backupService = scope.CreateBackupService();

        // Seed live DB with verifiable data
        using (var db = scope.CreateContext())
        {
            db.Classes.Add(new ClassEntity { ClassCode = "10A1", ClassName = "Lớp 10A1", SchoolYear = "2025-2026" });
            db.Students.Add(new StudentEntity
            {
                StudentPseudoId = "HS-LIVE001",
                ClassCode = "10A1",
                StudentOrder = 3,
                IsActive = true
            });
            await db.SaveChangesAsync();
        }

        // Case A: Non-SQLite / corrupted file
        var corruptFileName = "analytics_corrupt_test.db";
        var corruptPath = Path.Combine(scope.StoragePaths.BackupDirectory, corruptFileName);
        await File.WriteAllTextAsync(corruptPath, "THIS IS NOT A VALID SQLITE DATABASE FILE");

        var exCorrupt = Assert.Throws<InvalidOperationException>(() => backupService.RestoreBackup(corruptFileName));
        Assert.False(string.IsNullOrWhiteSpace(exCorrupt.Message));

        // Case B: Valid SQLite file missing required v1.12 tables (students, exams, submissions, question_banks)
        var missingSchemaFileName = "analytics_missing_tables.db";
        var missingSchemaPath = Path.Combine(scope.StoragePaths.BackupDirectory, missingSchemaFileName);
        using (var rawConn = new SqliteConnection($"Data Source={missingSchemaPath}"))
        {
            rawConn.Open();
            using var cmd = rawConn.CreateCommand();
            cmd.CommandText = "CREATE TABLE dummy_only (id INTEGER PRIMARY KEY); INSERT INTO dummy_only VALUES (1);";
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();

        var exSchema = Assert.Throws<InvalidOperationException>(() => backupService.RestoreBackup(missingSchemaFileName));
        Assert.False(string.IsNullOrWhiteSpace(exSchema.Message));

        // Verify live DB remains completely intact and readable
        using (var verifyDb = scope.CreateContext())
        {
            var student = await verifyDb.Students.SingleAsync();
            Assert.Equal("HS-LIVE001", student.StudentPseudoId);
            Assert.Equal(3, student.StudentOrder);
        }
    }

    [Fact]
    public void SqliteBackupService_ListBackups_ExcludesLegacyPreV112SnapshotsAndListsValidBackups()
    {
        using var scope = new FileDatabaseScope();
        var backupService = scope.CreateBackupService();

        var validBackupPath = backupService.CreateBackup();
        var validBackupName = Path.GetFileName(validBackupPath);

        var preRestoreName = "analytics_pre_restore_20260102_090000.db";
        File.Copy(validBackupPath, Path.Combine(scope.StoragePaths.BackupDirectory, preRestoreName));

        // Legacy schema-migration archives that MUST be hidden from restore listing
        var legacyArchive1 = "analytics_pre_v1_12_20260101_080000.db";
        var legacyArchive2 = "analytics_pre_v1_12_legacy.db";
        File.Copy(validBackupPath, Path.Combine(scope.StoragePaths.BackupDirectory, legacyArchive1));
        File.Copy(validBackupPath, Path.Combine(scope.StoragePaths.BackupDirectory, legacyArchive2));

        var listedNames = backupService.ListBackups().Select(f => f.Name).ToList();

        Assert.Contains(validBackupName, listedNames);
        Assert.Contains(preRestoreName, listedNames);
        Assert.DoesNotContain(legacyArchive1, listedNames);
        Assert.DoesNotContain(legacyArchive2, listedNames);
        Assert.DoesNotContain(listedNames, name =>
            name.StartsWith("analytics_pre_v1_12_", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Pseudonymizer_RegenerateAndSaveKey_ArchivesPreviousCorruptKeyAsBakAndSavesValidNewKey()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var tempDir = CreateIsolatedTempDir("pseudo_bak");
        try
        {
            var paths = new AppStoragePaths(tempDir);
            var corruptBytes = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 0x10, 0x20, 0x30, 0x40 };
            File.WriteAllBytes(paths.HmacKeyPath, corruptBytes);

            var service = new PseudonymizerService(paths);
            Assert.True(service.IsKeyUnreadable);
            Assert.False(service.KeyWasNewlyCreated);

            service.RegenerateAndSaveKey();

            var archivedFiles = Directory.GetFiles(paths.DataDirectory, "hmac.key.bak_*");
            var archivedPath = Assert.Single(archivedFiles);
            Assert.Equal(corruptBytes, File.ReadAllBytes(archivedPath));

            Assert.False(service.IsKeyUnreadable);
            Assert.False(string.IsNullOrWhiteSpace(service.KeyFingerprint));
            Assert.True(File.Exists(paths.HmacKeyPath));
            Assert.NotEqual(corruptBytes, File.ReadAllBytes(paths.HmacKeyPath));

            var reloaded = new PseudonymizerService(paths);
            Assert.False(reloaded.IsKeyUnreadable);
            Assert.False(reloaded.KeyWasNewlyCreated);
            Assert.Equal(service.KeyFingerprint, reloaded.KeyFingerprint);

            var id1 = service.PseudonymizeStudentCode("10A1|HS001");
            var id2 = reloaded.PseudonymizeStudentCode("10A1|HS001");
            Assert.StartsWith("HS-", id1);
            Assert.Equal(id1, id2);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void LockController_QuickLockRequiresPostWithAntiForgery_AndLockAllSessionsInvalidatesUnlockedSession()
    {
        // 1. Reflection check: QuickLock MUST be [HttpPost] + [ValidateAntiForgeryToken] and MUST NOT have [HttpGet]
        var quickLockMethod = typeof(LockController).GetMethod(nameof(LockController.QuickLock));
        Assert.NotNull(quickLockMethod);
        Assert.NotNull(quickLockMethod!.GetCustomAttribute<HttpPostAttribute>());
        Assert.NotNull(quickLockMethod.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        Assert.Null(quickLockMethod.GetCustomAttribute<HttpGetAttribute>());

        // 2. Functional check: AppLockService.LockAllSessions() immediately invalidates a previously unlocked session
        var tempDir = CreateIsolatedTempDir("lock_all_sessions");
        try
        {
            var paths = new AppStoragePaths(tempDir);
            var lockService = new AppLockService(paths);

            var setupCtx = new DefaultHttpContext();
            var setupRes = lockService.SetupPasscode(setupCtx, "Cô Minh Anh", "246810", "246810");
            Assert.True(setupRes.Success, setupRes.ErrorMessage);

            var setCookieHeader = setupCtx.Response.Headers.SetCookie
                .FirstOrDefault(h => h is not null && h.StartsWith($"{AppLockService.UnlockCookieName}=", StringComparison.Ordinal));
            Assert.False(string.IsNullOrWhiteSpace(setCookieHeader));
            var cookiePair = setCookieHeader!.Split(';', 2)[0];

            var unlockedCtx = new DefaultHttpContext();
            unlockedCtx.Request.Headers.Cookie = cookiePair;
            Assert.False(lockService.RequiresLockScreen(unlockedCtx));

            // Calling LockAllSessions() rotates the in-memory session token without needing HttpContext
            lockService.LockAllSessions();

            Assert.True(lockService.RequiresLockScreen(unlockedCtx));
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task DashboardController_ImportReplaceExisting_WhenAutoBackupFails_AbortsAndPreservesExistingData()
    {
        using var scope = new FileDatabaseScope();
        var pseudonymizer = new PseudonymizerService(scope.StoragePaths);

        // 1. Seed existing data into the file-backed SQLite DB
        using (var seedWb = BuildSimpleWorkbook("KT-ORIG", "10A1", "HS001", "SUB-ORIG-1", 8.0))
        using (var seedDb = scope.CreateContext())
        {
            var seedRes = await new ExcelImportService(seedDb, pseudonymizer)
                .ImportWorkbookAsync(seedWb, "original.xlsx", replaceExisting: false);
            Assert.True(seedRes.Success, string.Join(" | ", seedRes.Errors));
        }

        // 2. Block backup directory deterministically by replacing the empty backups/ directory with a regular file
        //    so SqliteBackupService.CreateBackup() fails on Directory.CreateDirectory() regardless of privileges
        Directory.Delete(scope.StoragePaths.BackupDirectory, recursive: true);
        File.WriteAllText(scope.StoragePaths.BackupDirectory, "blocked-backup-path");

        // 3. Attempt POST Import(replaceExisting: true) via DashboardController
        using (var replaceWb = BuildSimpleWorkbook("KT-NEW", "10A2", "HS999", "SUB-NEW-1", 9.5))
        using (var controllerDb = scope.CreateContext())
        {
            var controller = new DashboardController(
                controllerDb,
                new AnalyticsService(controllerDb),
                new ExcelImportService(controllerDb, pseudonymizer),
                scope.CreateBackupService(),
                scope.StoragePaths,
                new StubWebHostEnvironment(scope.TempDirectory))
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext()
                }
            };

            IFormFile formFile = new FormFile(replaceWb, 0, replaceWb.Length, "excelFile", "replace_attempt.xlsx");
            var actionResult = await controller.Import(formFile, replaceExisting: true);

            var viewResult = Assert.IsType<ViewResult>(actionResult);
            var vm = Assert.IsType<ImportPageViewModel>(viewResult.Model);
            Assert.NotNull(vm.Result);
            Assert.False(vm.Result!.Success);
            Assert.Contains("sao lưu", vm.Result.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("giữ nguyên", vm.Result.Message, StringComparison.OrdinalIgnoreCase);
        }

        // 4. Verify all original DB rows remain intact and replacement workbook was NOT imported
        using (var verifyDb = scope.CreateContext())
        {
            var classes = await verifyDb.Classes.ToListAsync();
            var exams = await verifyDb.Exams.ToListAsync();
            var submissions = await verifyDb.Submissions.ToListAsync();
            var students = await verifyDb.Students.ToListAsync();

            Assert.Single(classes);
            Assert.Equal("10A1", classes[0].ClassCode);

            Assert.Single(exams);
            Assert.Equal("KT-ORIG", exams[0].ExamCode);

            Assert.Single(submissions);
            Assert.Equal("SUB-ORIG-1", submissions[0].SubmissionCode);
            Assert.Equal(8.0, submissions[0].Score10!.Value, 4);

            Assert.Single(students);
            Assert.Equal(pseudonymizer.PseudonymizeStudentCode("HS001"), students[0].StudentPseudoId);
        }
    }

    private sealed class StubWebHostEnvironment : IWebHostEnvironment
    {
        public StubWebHostEnvironment(string contentRootPath)
        {
            ContentRootPath = contentRootPath;
            WebRootPath = contentRootPath;
            ContentRootFileProvider = new NullFileProvider();
            WebRootFileProvider = new NullFileProvider();
        }

        public string ApplicationName { get; set; } = "ExamAnalyticsDashboard.Tests";
        public IFileProvider WebRootFileProvider { get; set; }
        public string WebRootPath { get; set; }
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; }
        public IFileProvider ContentRootFileProvider { get; set; }
    }

    private static MemoryStream BuildSimpleWorkbook(
        string examCode,
        string classCode,
        string studentCode,
        string submissionCode,
        double score)
    {
        return new TestWorkbookBuilder()
            .AddSheet("DanhSachLop", new[] { "MaLop", "MaHS", "STT" }, new object?[][]
            {
                new object?[] { classCode, studentCode, 1 }
            })
            .AddSheet("DanhSachBai", new[] { "MaDe", "TenDe", "Lop", "Mon", "ThangDiem", "NgayThi" }, new object?[][]
            {
                new object?[] { examCode, $"Bài {examCode}", classCode, "Tin học 10", 10, "2026-10-01" }
            })
            .AddSheet("KetQua", new[] { "MaLuotLam", "MaDe", "MaLop", "MaHS", "Diem", "TrangThai" }, new object?[][]
            {
                new object?[] { submissionCode, examCode, classCode, studentCode, score, "VALID" }
            })
            .ToMemoryStream();
    }

    private static string CreateIsolatedTempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"edulens_{prefix}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // Ignore transient temp cleanup issues on Windows
        }
    }
}

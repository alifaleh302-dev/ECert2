using System.Collections.Concurrent;
using System.Globalization;
using ECert.Data;
using ECert.Models;
using ECert.Services;
using ECert.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using Xunit;

namespace ECert.Tests;

/// <summary>
/// Races the real admission/finance services against the real MySQL schema. Every participant
/// runs on its own DI scope (and therefore its own <see cref="ECertDbContext"/>), so the only
/// coordination is the production locking. Each test builds its own course, batch and phone
/// numbers, so it is safe inside the shared fixture database.
///
/// Several races are made deterministic by holding the batch row with an external
/// <c>SELECT ... FOR UPDATE</c> until every participant has taken its pre-lock read. That
/// reproduces the exact interleaving a slow/overloaded production server can hit.
/// </summary>
[Collection(AppCollection.Name)]
public class ConcurrencyTests
{
    private readonly AppFixture _fixture;
    private static int _phoneSequence;

    public ConcurrencyTests(AppFixture fixture) => _fixture = fixture;

    private IServiceScope NewScope() => _fixture.Factory.Services.CreateScope();

    // ===== Double approval =====

    [Fact]
    public async Task Concurrent_approvals_of_one_application_must_not_create_duplicate_enrollments()
    {
        var (_, batchId) = await CreateOpenBatchAsync(capacity: 5);
        var application = await SubmitAsync(batchId, UniquePhone());

        var failures = new ConcurrentBag<Exception>();
        Task ApproveOnceAsync() => Task.Run(async () =>
        {
            using var scope = NewScope();
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            try
            {
                await workflow.ApproveAsync(application.ApplicationId, "concurrency-test");
            }
            catch (Exception ex)
            {
                failures.Add(ex);
            }
        });

        var lockHolder = await BatchRowLock.AcquireAsync(_fixture.Factory.ConnectionString, batchId);
        Task first;
        Task second;
        try
        {
            first = ApproveOnceAsync();
            second = ApproveOnceAsync();
            // Let both transactions read the application and queue on the batch row.
            await Task.Delay(500);
            await lockHolder.ReleaseAsync();
            await Task.WhenAll(first, second);
        }
        finally
        {
            await lockHolder.DisposeAsync();
        }

        var counts = await _fixture.Factory.WithDbAsync(async db => new
        {
            Enrollments = await db.Registrations.CountAsync(r => r.BatchId == batchId),
            Invoices = await db.Invoices.CountAsync(i => i.Registration!.BatchId == batchId)
        });

        // Observed: the invariant holds, but not because of the workflow's stage check. Under
        // REPEATABLE READ the second call's ReloadAsync still sees the stale Submitted stage, so it
        // re-enters ApproveCoreAsync; its second InAppNotifications insert then violates
        // IX_InAppNotifications_StudentId_DedupeKey and the whole transaction rolls back. The test
        // stays green today, and will catch it if that dedupe index ever stops protecting this path.
        Assert.Equal(1, counts.Enrollments);
        Assert.Equal(1, counts.Invoices);
    }

    // ===== Seat capacity =====

    // Regression guard: approval used to take its REPEATABLE READ snapshot before the batch lock,
    // so every concurrent approval saw zero occupied seats. The workflow now runs READ COMMITTED.
    [Fact]
    public async Task Concurrent_approvals_cannot_oversell_a_limited_batch()
    {
        var (_, batchId) = await CreateOpenBatchAsync(capacity: 1);

        var applicationIds = new List<int>();
        for (var i = 0; i < 3; i++)
            applicationIds.Add((await SubmitAsync(batchId, UniquePhone())).ApplicationId);

        var failures = new ConcurrentBag<Exception>();
        Task ApproveAsync(int applicationId) => Task.Run(async () =>
        {
            using var scope = NewScope();
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            try
            {
                await workflow.ApproveAsync(applicationId, "concurrency-test");
            }
            catch (Exception ex)
            {
                failures.Add(ex);
            }
        });

        var lockHolder = await BatchRowLock.AcquireAsync(_fixture.Factory.ConnectionString, batchId);
        Task[] approvals;
        try
        {
            approvals = applicationIds.Select(ApproveAsync).ToArray();
            await Task.Delay(600);
            await lockHolder.ReleaseAsync();
            await Task.WhenAll(approvals);
        }
        finally
        {
            await lockHolder.DisposeAsync();
        }

        var state = await _fixture.Factory.WithDbAsync(async db => new
        {
            Occupied = await db.Registrations.CountAsync(r => r.BatchId == batchId &&
                (r.Status == EnrollmentStatuses.PendingPayment ||
                 r.Status == EnrollmentStatuses.Accepted ||
                 r.Status == EnrollmentStatuses.Suspended)),
            Approved = await db.Applications.CountAsync(a => a.BatchId == batchId &&
                (a.Stage == ApplicationStages.Approved || a.Stage == ApplicationStages.Enrolled))
        });

        Assert.True(state.Occupied <= 1, $"Occupied seats {state.Occupied} exceeded capacity 1.");
        Assert.Equal(1, state.Approved);
    }

    // ===== Concurrent payments =====

    [Fact]
    public async Task Concurrent_payments_cannot_overpay_an_invoice()
    {
        const decimal invoiceTotal = 500m;
        const decimal paymentAmount = 300m;

        var invoiceId = await _fixture.Factory.CreateInvoiceAsync(invoiceTotal);

        var firstClient = await SignInAdminAsync();
        var secondClient = await SignInAdminAsync();
        var firstToken = await firstClient.FetchTokenAsync($"/Payments/Add?invoiceId={invoiceId}");
        var secondToken = await secondClient.FetchTokenAsync($"/Payments/Add?invoiceId={invoiceId}");

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task PayAsync(AppClient client, string token) => Task.Run(async () =>
        {
            await gate.Task;
            await client.PostFormWithTokenAsync(token, "/Payments/Add", new[]
            {
                new KeyValuePair<string, string>("InvoiceId", invoiceId.ToString(CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>("Amount", paymentAmount.ToString(CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>("PaymentMethod", "Cash")
            });
        });

        var first = PayAsync(firstClient, firstToken);
        var second = PayAsync(secondClient, secondToken);
        gate.SetResult();
        await Task.WhenAll(first, second);

        var state = await _fixture.Factory.WithDbAsync(async db => new
        {
            Invoice = await db.Invoices.AsNoTracking().SingleAsync(i => i.InvoiceId == invoiceId),
            ActivePayments = await db.Payments.CountAsync(p => p.InvoiceId == invoiceId && !p.IsCancelled)
        });

        Assert.True(state.Invoice.PaidAmount <= state.Invoice.TotalAmount,
            $"Paid {state.Invoice.PaidAmount} exceeds the invoice total {state.Invoice.TotalAmount}.");
        Assert.True(state.Invoice.RemainingAmount >= 0m,
            $"Remaining amount went negative: {state.Invoice.RemainingAmount}.");
        // Both requests raced with 300 against a 500 invoice, so exactly one must be accepted.
        Assert.Equal(paymentAmount, state.Invoice.PaidAmount);
        Assert.Equal(1, state.ActivePayments);
    }

    // ===== Withdrawal + waitlist promotion =====

    [Fact]
    public async Task Concurrent_withdrawal_and_waitlist_promotion_keep_occupancy_within_capacity()
    {
        var (_, batchId) = await CreateOpenBatchAsync(capacity: 1);

        int enrollmentId;
        using (var scope = NewScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            var first = await workflow.SubmitAsync(new ApplicationSubmission
            {
                Profile = Profile(UniquePhone()),
                BatchId = batchId
            });
            var approved = await workflow.ApproveAsync(first.ApplicationId, "concurrency-test");
            enrollmentId = approved.EnrollmentId!.Value;

            var waiting = await workflow.SubmitAsync(new ApplicationSubmission
            {
                Profile = Profile(UniquePhone()),
                BatchId = batchId
            });
            Assert.Equal(ApplicationStages.Waitlisted, waiting.Stage);
        }

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failures = new ConcurrentBag<Exception>();

        async Task WithdrawAsync()
        {
            await gate.Task;
            using var scope = NewScope();
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            try
            {
                await workflow.WithdrawAsync(enrollmentId, "concurrency-test", "انسحاب تزامن");
            }
            catch (Exception ex)
            {
                failures.Add(ex);
            }
        }

        async Task PromoteAsync()
        {
            await gate.Task;
            using var scope = NewScope();
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            try
            {
                await workflow.PromoteWaitlistAsync(batchId, "concurrency-test");
            }
            catch (Exception ex)
            {
                failures.Add(ex);
            }
        }

        var withdraw = WithdrawAsync();
        var promote = PromoteAsync();
        gate.SetResult();
        await Task.WhenAll(withdraw, promote);

        Assert.Empty(failures);

        var state = await _fixture.Factory.WithDbAsync(async db => new
        {
            Occupied = await db.Registrations.CountAsync(r => r.BatchId == batchId &&
                (r.Status == EnrollmentStatuses.PendingPayment ||
                 r.Status == EnrollmentStatuses.Accepted ||
                 r.Status == EnrollmentStatuses.Suspended)),
            Enrollments = await db.Registrations.CountAsync(r => r.BatchId == batchId),
            Waitlisted = await db.Applications.CountAsync(a => a.BatchId == batchId && a.Stage == ApplicationStages.Waitlisted),
            ApprovedOrEnrolled = await db.Applications.CountAsync(a => a.BatchId == batchId &&
                (a.Stage == ApplicationStages.Approved || a.Stage == ApplicationStages.Enrolled))
        });

        Assert.True(state.Occupied <= 1, $"Occupied seats {state.Occupied} exceeded capacity 1.");
        Assert.Equal(1, state.Occupied);
        Assert.Equal(0, state.Waitlisted);
        Assert.Equal(1, state.ApprovedOrEnrolled);
        // The withdrawn enrollment plus exactly one promoted enrollment: no duplicate promotion.
        Assert.Equal(2, state.Enrollments);
    }

    // ===== Number generation =====

    [Fact]
    public async Task Concurrent_submissions_to_the_same_batch_are_serialized_and_get_unique_numbers()
    {
        const int count = 8;
        var (_, batchId) = await CreateOpenBatchAsync(capacity: count);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var numbers = new ConcurrentBag<string>();
        var failures = new ConcurrentBag<Exception>();

        var tasks = Enumerable.Range(0, count).Select(_ => Task.Run(async () =>
        {
            await gate.Task;
            using var scope = NewScope();
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            try
            {
                var application = await workflow.SubmitAsync(new ApplicationSubmission
                {
                    Profile = Profile(UniquePhone()),
                    BatchId = batchId
                });
                numbers.Add(application.ApplicationNumber);
            }
            catch (Exception ex)
            {
                failures.Add(ex);
            }
        })).ToArray();

        gate.SetResult();
        await Task.WhenAll(tasks);

        Assert.Empty(failures);
        Assert.Equal(count, numbers.Count);
        Assert.Equal(count, numbers.Distinct(StringComparer.Ordinal).Count());

        var persisted = await _fixture.Factory.WithDbAsync(db =>
            db.Applications.CountAsync(a => a.BatchId == batchId));
        Assert.Equal(count, persisted);
    }

    // Regression guard: NextEnrollmentNumberAsync used to read Registrations through a snapshot
    // taken before the batch lock, so six approvals all computed REG-2026-00001. READ COMMITTED
    // plus the batch row lock now makes each approval see the previous registration.
    [Fact]
    public async Task Concurrent_approvals_in_the_same_batch_must_get_unique_registration_numbers()
    {
        const int count = 6;
        var (_, batchId) = await CreateOpenBatchAsync(capacity: count);

        var applicationIds = new List<int>();
        for (var i = 0; i < count; i++)
            applicationIds.Add((await SubmitAsync(batchId, UniquePhone())).ApplicationId);

        var failures = new ConcurrentBag<Exception>();
        Task ApproveAsync(int applicationId) => Task.Run(async () =>
        {
            using var scope = NewScope();
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            try
            {
                await workflow.ApproveAsync(applicationId, "concurrency-test");
            }
            catch (Exception ex)
            {
                failures.Add(ex);
            }
        });

        var lockHolder = await BatchRowLock.AcquireAsync(_fixture.Factory.ConnectionString, batchId);
        Task[] approvals;
        try
        {
            approvals = applicationIds.Select(ApproveAsync).ToArray();
            await Task.Delay(600);
            await lockHolder.ReleaseAsync();
            await Task.WhenAll(approvals);
        }
        finally
        {
            await lockHolder.DisposeAsync();
        }

        var requestNumbers = await _fixture.Factory.WithDbAsync(db =>
            db.Registrations.Where(r => r.BatchId == batchId)
                .Select(r => r.RequestNumber).ToListAsync());

        Assert.Empty(failures);
        Assert.Equal(count, requestNumbers.Count);
        Assert.Equal(count, requestNumbers.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task Concurrent_submissions_to_different_batches_never_persist_duplicate_application_numbers()
    {
        const int count = 6;
        var batchIds = new List<int>();
        for (var i = 0; i < count; i++)
        {
            var (_, batchId) = await CreateOpenBatchAsync(capacity: 5);
            batchIds.Add(batchId);
        }

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failures = new ConcurrentBag<Exception>();

        var tasks = batchIds.Select(batchId => Task.Run(async () =>
        {
            await gate.Task;
            using var scope = NewScope();
            var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
            try
            {
                await workflow.SubmitAsync(new ApplicationSubmission
                {
                    Profile = Profile(UniquePhone()),
                    BatchId = batchId
                });
            }
            catch (Exception ex)
            {
                failures.Add(ex);
            }
        })).ToArray();

        gate.SetResult();
        await Task.WhenAll(tasks);

        // The shared NumberSequences counter allocates each number under a row lock, so different
        // batches no longer compute the same max+1 value and every submission can succeed.
        Assert.Empty(failures);

        var applicationNumbers = await _fixture.Factory.WithDbAsync(db =>
            db.Applications
                .Where(a => batchIds.Contains(a.BatchId))
                .Select(a => a.ApplicationNumber)
                .ToListAsync());

        Assert.Equal(count, applicationNumbers.Count);
        Assert.Equal(count, applicationNumbers.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task Concurrent_student_creation_assigns_unique_student_numbers()
    {
        const int count = 8;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failures = new ConcurrentBag<Exception>();
        var numbers = new ConcurrentBag<string>();

        var tasks = Enumerable.Range(0, count).Select(_ => Task.Run(async () =>
        {
            await gate.Task;
            using var scope = NewScope();
            var directory = scope.ServiceProvider.GetRequiredService<StudentDirectoryService>();
            try
            {
                var student = await directory.FindOrCreateAsync(Profile(UniquePhone()));
                numbers.Add(student.StudentNumber);
            }
            catch (Exception ex)
            {
                failures.Add(ex);
            }
        })).ToArray();

        gate.SetResult();
        await Task.WhenAll(tasks);

        Assert.Empty(failures);
        Assert.Equal(count, numbers.Count);
        Assert.Equal(count, numbers.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task Number_sequence_schema_migration_is_idempotent()
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var scope = NewScope();
            var migration = scope.ServiceProvider.GetRequiredService<NumberSequenceSchemaMigrationService>();
            await migration.EnsureAsync();
        }

        Assert.True(await _fixture.Factory.TableExistsAsync("NumberSequences"));
        Assert.True(await _fixture.Factory.IndexExistsAsync("Registrations", "UX_Registrations_RequestNumber"));
    }

    // ===== Helpers =====

    private async Task<Application> SubmitAsync(int batchId, string phone)
    {
        using var scope = NewScope();
        var workflow = scope.ServiceProvider.GetRequiredService<EnrollmentWorkflowService>();
        return await workflow.SubmitAsync(new ApplicationSubmission
        {
            Profile = Profile(phone),
            BatchId = batchId
        });
    }

    private async Task<AppClient> SignInAdminAsync()
    {
        var client = AppClient.Create(_fixture.Factory);
        var landing = await client.LoginAsync("admin", TestAppFactory.AdminPassword);
        Assert.Equal("/Dashboard", landing);
        return client;
    }

    private async Task<(int CourseId, int BatchId)> CreateOpenBatchAsync(
        int capacity = 10, int holdHours = 72, string policy = PaymentPolicies.AnyPayment,
        decimal? priceOverride = null)
    {
        var courseId = await _fixture.Factory.CreateCourseAsync($"دورة تزامن {Guid.NewGuid():N}"[..28]);

        var batchId = await _fixture.Factory.WithDbAsync(async db =>
        {
            db.CourseFees.Add(new CourseFee
            {
                CourseId = courseId,
                Name = "رسوم الشهادة",
                FeeType = CourseFeeTypes.Certificate,
                Amount = 100m,
                IsOptional = true,
                IsActive = true,
                CreatedAt = DateTime.Now
            });

            var batch = new CourseBatch
            {
                CourseId = courseId,
                BatchCode = $"C-{Guid.NewGuid():N}"[..12],
                Name = "دفعة تزامن",
                Capacity = capacity,
                Status = BatchStatuses.Open,
                DeliveryMode = DeliveryModes.InPerson,
                PriceOverride = priceOverride,
                SeatHoldHours = holdHours,
                PaymentPolicy = policy,
                RegistrationOpenFrom = DateTime.Today.AddDays(-1),
                RegistrationOpenTo = DateTime.Today.AddDays(30),
                StartDate = DateTime.Today.AddDays(40),
                CreatedAt = DateTime.Now
            };
            db.CourseBatches.Add(batch);
            await db.SaveChangesAsync();
            return batch.BatchId;
        });

        return (courseId, batchId);
    }

    private static string UniquePhone()
    {
        var sequence = Interlocked.Increment(ref _phoneSequence);
        return "077" + (1_000_000 + sequence).ToString("D7", CultureInfo.InvariantCulture);
    }

    private static StudentProfile Profile(string phone) => new()
    {
        FullNameArabic = "طالب تزامن",
        FullNameEnglish = "Concurrency Student",
        Gender = "Male",
        Phone = phone,
        Email = $"{phone}@example.com"
    };

    /// <summary>
    /// Holds the batch row exactly the way <c>EnrollmentWorkflowService</c> does, so a test can
    /// queue every participant behind it after they have already taken their pre-lock reads.
    /// </summary>
    private sealed class BatchRowLock : IAsyncDisposable
    {
        private readonly MySqlConnection _connection;
        private readonly MySqlTransaction _transaction;
        private bool _released;

        private BatchRowLock(MySqlConnection connection, MySqlTransaction transaction)
        {
            _connection = connection;
            _transaction = transaction;
        }

        public static async Task<BatchRowLock> AcquireAsync(string connectionString, int batchId)
        {
            var connection = new MySqlConnection(connectionString);
            await connection.OpenAsync();
            var transaction = connection.BeginTransaction();

            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT `BatchId` FROM `CourseBatches` WHERE `BatchId` = @id FOR UPDATE";
            command.Parameters.AddWithValue("@id", batchId);
            await command.ExecuteScalarAsync();

            return new BatchRowLock(connection, transaction);
        }

        public async Task ReleaseAsync()
        {
            if (_released) return;
            _released = true;
            await _transaction.CommitAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await ReleaseAsync();
            await _transaction.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }
}

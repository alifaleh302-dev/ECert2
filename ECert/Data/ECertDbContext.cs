using ECert.Models;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace ECert.Data;

public class ECertDbContext : DbContext, IDataProtectionKeyContext
{
    public ECertDbContext(DbContextOptions<ECertDbContext> options) : base(options) { }

    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<UserCourse> UserCourses => Set<UserCourse>();
    public DbSet<UserCategory> UserCategories => Set<UserCategory>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Course> Courses => Set<Course>();
    public DbSet<Instructor> Instructors => Set<Instructor>();
    public DbSet<CourseInstructor> CourseInstructors => Set<CourseInstructor>();
    public DbSet<CoursePartner> CoursePartners => Set<CoursePartner>();
    public DbSet<Registration> Registrations => Set<Registration>();
    public DbSet<Student> Students => Set<Student>();
    public DbSet<StudentOtpChallenge> StudentOtpChallenges => Set<StudentOtpChallenge>();
    public DbSet<StudentAccountInvitation> StudentAccountInvitations => Set<StudentAccountInvitation>();
    public DbSet<StudentRefreshToken> StudentRefreshTokens => Set<StudentRefreshToken>();
    public DbSet<StudentProfileChangeRequest> StudentProfileChangeRequests => Set<StudentProfileChangeRequest>();
    public DbSet<StudentNotificationRead> StudentNotificationReads => Set<StudentNotificationRead>();
    public DbSet<NumberSequence> NumberSequences => Set<NumberSequence>();
    public DbSet<CourseBatch> CourseBatches => Set<CourseBatch>();
    public DbSet<Application> Applications => Set<Application>();
    public DbSet<ApplicationPhoneVerification> ApplicationPhoneVerifications => Set<ApplicationPhoneVerification>();
    public DbSet<GuestApplicationAccessToken> GuestApplicationAccessTokens => Set<GuestApplicationAccessToken>();
    public DbSet<ApplicationFee> ApplicationFees => Set<ApplicationFee>();
    public DbSet<ApplicationMessage> ApplicationMessages => Set<ApplicationMessage>();
    public DbSet<ApplicationContactVerification> ApplicationContactVerifications => Set<ApplicationContactVerification>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceItem> InvoiceItems => Set<InvoiceItem>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<CourseFee> CourseFees => Set<CourseFee>();
    public DbSet<RegistrationFee> RegistrationFees => Set<RegistrationFee>();
    public DbSet<Certificate> Certificates => Set<Certificate>();
    public DbSet<CertificateDesign> CertificateDesigns => Set<CertificateDesign>();
    public DbSet<CertificateDesignElement> CertificateDesignElements => Set<CertificateDesignElement>();
    public DbSet<Post> Posts => Set<Post>();
    public DbSet<ContentItem> ContentItems => Set<ContentItem>();
    public DbSet<ContentTag> ContentTags => Set<ContentTag>();
    public DbSet<ContentItemTag> ContentItemTags => Set<ContentItemTag>();
    public DbSet<ContentRead> ContentReads => Set<ContentRead>();
    public DbSet<NotificationTemplate> NotificationTemplates => Set<NotificationTemplate>();
    public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();
    public DbSet<InAppNotification> InAppNotifications => Set<InAppNotification>();
    public DbSet<NotificationRoutingRule> NotificationRoutingRules => Set<NotificationRoutingRule>();
    public DbSet<StudentPushDevice> StudentPushDevices => Set<StudentPushDevice>();
    public DbSet<AppNotification> Notifications => Set<AppNotification>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<PhoneCountry> PhoneCountries => Set<PhoneCountry>();
    public DbSet<SiteSetting> SiteSettings => Set<SiteSetting>();
    public DbSet<HeroSlide> HeroSlides => Set<HeroSlide>();
    public DbSet<HeroAnimatedText> HeroAnimatedTexts => Set<HeroAnimatedText>();
    public DbSet<SocialLink> SocialLinks => Set<SocialLink>();
    public DbSet<ContactInfo> ContactInfos => Set<ContactInfo>();
    public DbSet<StatCard> StatCards => Set<StatCard>();
    public DbSet<HomepageSection> HomepageSections => Set<HomepageSection>();
    public DbSet<ThemeSetting> ThemeSettings => Set<ThemeSetting>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();
    public DbSet<University> Universities => Set<University>();
    public DbSet<College> Colleges => Set<College>();
    public DbSet<AcademicSpecialization> AcademicSpecializations => Set<AcademicSpecialization>();
    public DbSet<AcademicLevelOption> AcademicLevelOptions => Set<AcademicLevelOption>();
    public DbSet<CashboxTransfer> CashboxTransfers => Set<CashboxTransfer>();
    public DbSet<CustodyEntry> CustodyEntries => Set<CustodyEntry>();
    public DbSet<CustodyHandover> CustodyHandovers => Set<CustodyHandover>();
    public DbSet<Refund> Refunds => Set<Refund>();
    public DbSet<ExemptionRequest> ExemptionRequests => Set<ExemptionRequest>();
    public DbSet<StaffTask> StaffTasks => Set<StaffTask>();
    public DbSet<FinancialAuditEntry> FinancialAuditEntries => Set<FinancialAuditEntry>();
    public DbSet<AccountingPeriodLock> AccountingPeriodLocks => Set<AccountingPeriodLock>();
    public DbSet<ExpenseCategory> ExpenseCategories => Set<ExpenseCategory>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<ExpenseAttachment> ExpenseAttachments => Set<ExpenseAttachment>();
    public DbSet<InstallmentPlan> InstallmentPlans => Set<InstallmentPlan>();
    public DbSet<Installment> Installments => Set<Installment>();
    public DbSet<SecuritySettings> SecuritySettings => Set<SecuritySettings>();
    public DbSet<CertificateExportSettings> CertificateExportSettings => Set<CertificateExportSettings>();
    public DbSet<WhatsAppSettings> WhatsAppSettings => Set<WhatsAppSettings>();

    public DbSet<OtpPolicy> OtpPolicy => Set<OtpPolicy>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Ignore computed properties
        modelBuilder.Entity<Course>().Ignore(c => c.FinalPrice);
        modelBuilder.Entity<Course>().Ignore(c => c.CertificateFeeAmount);
        modelBuilder.Entity<Course>().Ignore(c => c.CertificateFeeName);
        modelBuilder.Entity<Course>().Ignore(c => c.CertificateFeeDescription);
        modelBuilder.Entity<Course>().Ignore(c => c.CertificateFee);
        modelBuilder.Entity<Course>().Ignore(c => c.HasCertificateFee);
        modelBuilder.Entity<Course>().Ignore(c => c.IsFree);
        modelBuilder.Entity<CourseBatch>().Ignore(b => b.FinalPrice);
        modelBuilder.Entity<CourseBatch>().Ignore(b => b.EffectivePrice);
        modelBuilder.Entity<CourseBatch>().Ignore(b => b.IsFree);
        modelBuilder.Entity<CourseBatch>().Ignore(b => b.CertificateFeeAmount);
        modelBuilder.Entity<CourseBatch>().Ignore(b => b.CertificateFeeName);
        modelBuilder.Entity<CourseBatch>().Ignore(b => b.CertificateFeeDescription);
        modelBuilder.Entity<CourseBatch>().Ignore(b => b.CertificateFee);
        modelBuilder.Entity<CourseBatch>().Ignore(b => b.HasCertificateFee);
        modelBuilder.Entity<Invoice>().Ignore(i => i.RemainingAmount);

        modelBuilder.Entity<CourseFee>()
            .HasOne(f => f.Batch)
            .WithMany(b => b.Fees)
            .HasForeignKey(f => f.BatchId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<CourseFee>()
            .HasIndex(f => new { f.BatchId, f.SortOrder });

        modelBuilder.Entity<RegistrationFee>()
            .HasOne(f => f.Registration)
            .WithMany(r => r.Fees)
            .HasForeignKey(f => f.RegistrationId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<RegistrationFee>()
            .HasOne(f => f.CourseFee)
            .WithMany()
            .HasForeignKey(f => f.CourseFeeId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<RegistrationFee>()
            .HasIndex(f => f.RegistrationId);

        modelBuilder.Entity<InvoiceItem>()
            .HasOne(i => i.Invoice)
            .WithMany(v => v.Items)
            .HasForeignKey(i => i.InvoiceId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<InvoiceItem>()
            .HasIndex(i => new { i.InvoiceId, i.SortOrder });

        // User Roles
        modelBuilder.Entity<UserRole>()
            .HasOne(ur => ur.User)
            .WithMany(u => u.UserRoles)
            .HasForeignKey(ur => ur.UserId);

        modelBuilder.Entity<UserRole>()
            .HasOne(ur => ur.Role)
            .WithMany(r => r.UserRoles)
            .HasForeignKey(ur => ur.RoleId);

        // Course assignments that confine a user to a set of courses.
        modelBuilder.Entity<UserCourse>()
            .HasOne(uc => uc.User)
            .WithMany(u => u.CourseAssignments)
            .HasForeignKey(uc => uc.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<UserCourse>()
            .HasOne(uc => uc.Course)
            .WithMany()
            .HasForeignKey(uc => uc.CourseId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<UserCourse>()
            .HasIndex(uc => new { uc.UserId, uc.CourseId })
            .IsUnique();

        // Category assignments that confine a user to every course in a category.
        modelBuilder.Entity<UserCategory>()
            .HasOne(uc => uc.User)
            .WithMany(u => u.CategoryAssignments)
            .HasForeignKey(uc => uc.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<UserCategory>()
            .HasOne(uc => uc.Category)
            .WithMany()
            .HasForeignKey(uc => uc.CategoryId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<UserCategory>()
            .HasIndex(uc => new { uc.UserId, uc.CategoryId })
            .IsUnique();

        // Role Permissions
        modelBuilder.Entity<RolePermission>()
            .HasOne(rp => rp.Role)
            .WithMany(r => r.RolePermissions)
            .HasForeignKey(rp => rp.RoleId);

        modelBuilder.Entity<RolePermission>()
            .HasOne(rp => rp.Permission)
            .WithMany(p => p.RolePermissions)
            .HasForeignKey(rp => rp.PermissionId);

        // Course relationships
        modelBuilder.Entity<Course>()
            .HasOne(c => c.Category)
            .WithMany(cat => cat.Courses)
            .HasForeignKey(c => c.CategoryId);

        modelBuilder.Entity<Course>()
            .HasOne(c => c.CertificateDesign)
            .WithMany()
            .HasForeignKey(c => c.CertificateDesignId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<CourseInstructor>()
            .HasOne(ci => ci.Batch)
            .WithMany(b => b.CourseInstructors)
            .HasForeignKey(ci => ci.BatchId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<CourseInstructor>()
            .HasOne(ci => ci.Instructor)
            .WithMany(i => i.CourseInstructors)
            .HasForeignKey(ci => ci.InstructorId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<CourseInstructor>()
            .HasIndex(ci => new { ci.BatchId, ci.InstructorId })
            .IsUnique();

        modelBuilder.Entity<CoursePartner>()
            .HasOne(cp => cp.Course)
            .WithMany(c => c.Partners)
            .HasForeignKey(cp => cp.CourseId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<CoursePartner>()
            .HasIndex(cp => new { cp.CourseId, cp.SortOrder });

        // Academic catalog
        modelBuilder.Entity<College>()
            .HasOne(c => c.University)
            .WithMany(u => u.Colleges)
            .HasForeignKey(c => c.UniversityId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<AcademicSpecialization>()
            .HasOne(s => s.College)
            .WithMany(c => c.Specializations)
            .HasForeignKey(s => s.CollegeId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<AcademicLevelOption>()
            .HasOne(l => l.AcademicSpecialization)
            .WithMany(s => s.Levels)
            .HasForeignKey(l => l.AcademicSpecializationId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<AcademicLevelOption>()
            .HasIndex(l => new { l.AcademicSpecializationId, l.LevelName })
            .IsUnique();

        // Registration
        modelBuilder.Entity<Registration>()
            .HasOne(r => r.Course)
            .WithMany(c => c.Registrations)
            .HasForeignKey(r => r.CourseId);

        modelBuilder.Entity<Registration>()
            .HasOne(r => r.Student)
            .WithMany(s => s.Enrollments)
            .HasForeignKey(r => r.StudentId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Registration>()
            .HasOne(r => r.Batch)
            .WithMany(b => b.Enrollments)
            .HasForeignKey(r => r.BatchId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Registration>()
            .HasIndex(r => new { r.BatchId, r.Status });

        // Student identity
        modelBuilder.Entity<Student>()
            .HasOne(s => s.University)
            .WithMany()
            .HasForeignKey(s => s.UniversityId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Student>()
            .HasOne(s => s.College)
            .WithMany()
            .HasForeignKey(s => s.CollegeId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Student>()
            .HasOne(s => s.AcademicSpecialization)
            .WithMany()
            .HasForeignKey(s => s.AcademicSpecializationId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Student>()
            .HasOne(s => s.User)
            .WithMany()
            .HasForeignKey(s => s.UserId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Student>()
            .HasOne(s => s.MergedInto)
            .WithMany()
            .HasForeignKey(s => s.MergedIntoStudentId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Student>().HasIndex(s => s.Phone).IsUnique();
        modelBuilder.Entity<Student>().HasIndex(s => s.MergedIntoStudentId);
        modelBuilder.Entity<Student>().HasIndex(s => s.StudentNumber).IsUnique();
        modelBuilder.Entity<Student>().HasIndex(s => s.Email);

        modelBuilder.Entity<StudentAccountInvitation>()
            .HasIndex(x => new { x.ReviewId, x.StudentId }).IsUnique();
        modelBuilder.Entity<StudentAccountInvitation>()
            .HasIndex(x => new { x.StudentId, x.RequestedAtUtc });
        modelBuilder.Entity<StudentAccountInvitation>()
            .HasOne(x => x.Student).WithMany().HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<StudentOtpChallenge>()
            .HasOne(c => c.Student)
            .WithMany()
            .HasForeignKey(c => c.StudentId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<StudentOtpChallenge>()
            .HasIndex(c => new { c.StudentId, c.Channel, c.CreatedAt });

        modelBuilder.Entity<StudentOtpChallenge>().HasIndex(c => c.ExpiresAt);

        modelBuilder.Entity<StudentRefreshToken>()
            .HasOne(t => t.Student)
            .WithMany(s => s.RefreshTokens)
            .HasForeignKey(t => t.StudentId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<StudentRefreshToken>().HasIndex(t => t.TokenHash).IsUnique();
        modelBuilder.Entity<StudentRefreshToken>().HasIndex(t => new { t.StudentId, t.ExpiresAt });

        modelBuilder.Entity<StudentProfileChangeRequest>()
            .HasOne(r => r.Student)
            .WithMany()
            .HasForeignKey(r => r.StudentId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<StudentProfileChangeRequest>()
            .HasIndex(r => new { r.StudentId, r.Status, r.RequestedAt });

        modelBuilder.Entity<AppNotification>()
            .HasOne(n => n.Student)
            .WithMany()
            .HasForeignKey(n => n.StudentId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<AppNotification>()
            .HasIndex(n => new { n.StudentId, n.Status });

        modelBuilder.Entity<ApplicationMessage>()
            .HasOne(m => m.Application)
            .WithMany()
            .HasForeignKey(m => m.ApplicationId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ApplicationMessage>()
            .HasOne(m => m.Student)
            .WithMany()
            .HasForeignKey(m => m.StudentId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<ApplicationMessage>()
            .HasOne(m => m.Notification)
            .WithMany()
            .HasForeignKey(m => m.NotificationId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<ApplicationMessage>()
            .HasIndex(m => new { m.ApplicationId, m.CreatedAt });

        modelBuilder.Entity<ApplicationContactVerification>()
            .HasOne(v => v.Application)
            .WithMany()
            .HasForeignKey(v => v.ApplicationId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ApplicationContactVerification>()
            .HasIndex(v => new { v.ApplicationId, v.Channel })
            .IsUnique();

        modelBuilder.Entity<StudentNotificationRead>()
            .HasOne<Student>()
            .WithMany()
            .HasForeignKey(r => r.StudentId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<StudentNotificationRead>()
            .HasIndex(r => new { r.StudentId, r.NotificationKey })
            .IsUnique();

        // Batches (intakes)
        modelBuilder.Entity<CourseBatch>()
            .HasOne(b => b.Course)
            .WithMany(c => c.Batches)
            .HasForeignKey(b => b.CourseId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<CourseBatch>().HasIndex(b => new { b.CourseId, b.BatchCode }).IsUnique();
        modelBuilder.Entity<CourseBatch>().HasIndex(b => b.Status);

        // Applications (intake workflow)
        modelBuilder.Entity<Application>()
            .HasOne(a => a.Student)
            .WithMany(s => s.Applications)
            .HasForeignKey(a => a.StudentId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Application>()
            .HasOne(a => a.Batch)
            .WithMany(b => b.Applications)
            .HasForeignKey(a => a.BatchId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Application>()
            .HasOne(a => a.Course)
            .WithMany()
            .HasForeignKey(a => a.CourseId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Application>()
            .HasOne(a => a.Enrollment)
            .WithOne()
            .HasForeignKey<Application>(a => a.EnrollmentId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Application>().HasIndex(a => a.ApplicationNumber).IsUnique();
        modelBuilder.Entity<Application>().HasIndex(a => new { a.BatchId, a.Stage });
        modelBuilder.Entity<Application>().HasIndex(a => a.StudentId);
        modelBuilder.Entity<Application>().HasIndex(a => new { a.IdentityStatus, a.SubmittedAt });
        modelBuilder.Entity<Application>().HasIndex(a => a.SubmittedPhone);
        modelBuilder.Entity<Application>().HasIndex(a => a.SubmittedEmail);
        modelBuilder.Entity<Application>().HasIndex(a => a.DeletedAt);
        modelBuilder.Entity<Application>().HasQueryFilter(a => a.DeletedAt == null);

        modelBuilder.Entity<ApplicationPhoneVerification>()
            .HasOne(v => v.Application)
            .WithMany()
            .HasForeignKey(v => v.ApplicationId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<ApplicationPhoneVerification>()
            .HasIndex(v => new { v.ApplicationId, v.Purpose });
        modelBuilder.Entity<ApplicationPhoneVerification>()
            .HasIndex(v => new { v.Destination, v.Purpose, v.CreatedAt });
        modelBuilder.Entity<ApplicationPhoneVerification>()
            .HasIndex(v => v.ExpiresAt);

        modelBuilder.Entity<GuestApplicationAccessToken>()
            .HasOne(t => t.Application)
            .WithMany()
            .HasForeignKey(t => t.ApplicationId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<GuestApplicationAccessToken>().HasIndex(t => t.TokenHash).IsUnique();
        modelBuilder.Entity<GuestApplicationAccessToken>().HasIndex(t => new { t.ApplicationId, t.RevokedAt });

        modelBuilder.Entity<ApplicationFee>()
            .HasOne(f => f.Application)
            .WithMany(a => a.Fees)
            .HasForeignKey(f => f.ApplicationId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ApplicationFee>()
            .HasOne(f => f.CourseFee)
            .WithMany()
            .HasForeignKey(f => f.CourseFeeId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<ApplicationFee>().HasIndex(f => f.ApplicationId);

        modelBuilder.Entity<Registration>()
            .HasOne(r => r.University)
            .WithMany()
            .HasForeignKey(r => r.UniversityId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Registration>()
            .HasOne(r => r.College)
            .WithMany()
            .HasForeignKey(r => r.CollegeId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Registration>()
            .HasOne(r => r.AcademicSpecialization)
            .WithMany()
            .HasForeignKey(r => r.AcademicSpecializationId)
            .OnDelete(DeleteBehavior.Restrict);

        // Invoice
        modelBuilder.Entity<Invoice>()
            .HasOne(i => i.Registration)
            .WithOne(r => r.Invoice)
            .HasForeignKey<Invoice>(i => i.RegistrationId);

        // Payment
        modelBuilder.Entity<Payment>()
            .HasOne(p => p.Invoice)
            .WithMany(i => i.Payments)
            .HasForeignKey(p => p.InvoiceId);

        // Certificate
        modelBuilder.Entity<Certificate>()
            .HasOne(c => c.Registration)
            .WithOne(r => r.Certificate)
            .HasForeignKey<Certificate>(c => c.RegistrationId);

        modelBuilder.Entity<Certificate>()
            .HasOne(c => c.Batch)
            .WithMany()
            .HasForeignKey(c => c.BatchId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Certificate>()
            .HasIndex(c => c.CertificateNumber)
            .IsUnique();

        modelBuilder.Entity<Certificate>()
            .HasIndex(c => c.PublicId)
            .IsUnique();

        modelBuilder.Entity<Certificate>()
            .HasIndex(c => c.VerificationCode)
            .IsUnique();

        modelBuilder.Entity<Certificate>()
            .HasIndex(c => c.Source);

        // Financial custody / refunds / audit trail
        modelBuilder.Entity<CustodyEntry>()
            .HasOne(e => e.User)
            .WithMany()
            .HasForeignKey(e => e.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<CustodyEntry>()
            .HasIndex(e => new { e.UserId, e.CreatedAt });

        modelBuilder.Entity<CustodyHandover>()
            .HasOne(h => h.User)
            .WithMany()
            .HasForeignKey(h => h.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<CustodyHandover>()
            .HasIndex(h => new { h.Status, h.RequestedAt });

        modelBuilder.Entity<Refund>()
            .HasOne(r => r.Invoice)
            .WithMany()
            .HasForeignKey(r => r.InvoiceId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Refund>()
            .HasIndex(r => r.InvoiceId);

        modelBuilder.Entity<Refund>()
            .HasIndex(r => r.RequestedByUserId);

        modelBuilder.Entity<Refund>()
            .HasIndex(r => r.PublicId)
            .IsUnique();

        modelBuilder.Entity<CourseBatch>()
            .Property(b => b.ExemptionCapAmount)
            .HasPrecision(18, 2);

        modelBuilder.Entity<ExemptionRequest>()
            .Property(r => r.Amount)
            .HasPrecision(18, 2);

        modelBuilder.Entity<ExemptionRequest>()
            .HasOne(r => r.Registration)
            .WithMany()
            .HasForeignKey(r => r.RegistrationId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ExemptionRequest>()
            .HasOne(r => r.Invoice)
            .WithMany()
            .HasForeignKey(r => r.InvoiceId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ExemptionRequest>()
            .HasOne(r => r.Batch)
            .WithMany()
            .HasForeignKey(r => r.BatchId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<ExemptionRequest>()
            .HasIndex(r => r.PublicId)
            .IsUnique();

        modelBuilder.Entity<ExemptionRequest>()
            .HasIndex(r => new { r.InvoiceId, r.Status });

        modelBuilder.Entity<ExemptionRequest>()
            .HasIndex(r => new { r.BatchId, r.Status });

        modelBuilder.Entity<ExemptionRequest>()
            .HasIndex(r => r.RequestedByUserId);

        modelBuilder.Entity<StaffTask>()
            .HasOne(t => t.User)
            .WithMany()
            .HasForeignKey(t => t.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<StaffTask>()
            .HasIndex(t => new { t.UserId, t.DedupeKey })
            .IsUnique();

        modelBuilder.Entity<StaffTask>()
            .HasIndex(t => new { t.UserId, t.Status, t.CreatedAt });

        modelBuilder.Entity<StaffTask>()
            .HasIndex(t => new { t.EntityType, t.EntityId });

        modelBuilder.Entity<Payment>()
            .HasIndex(p => p.PublicId)
            .IsUnique();

        modelBuilder.Entity<FinancialAuditEntry>()
            .HasIndex(e => e.Timestamp);

        modelBuilder.Entity<FinancialAuditEntry>()
            .HasIndex(e => e.ActionType);

        modelBuilder.Entity<Expense>()
            .HasMany(e => e.Attachments)
            .WithOne(a => a.Expense)
            .HasForeignKey(a => a.ExpenseId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Expense>()
            .HasIndex(e => e.SubmittedByUserId);

        // Restrict: deleting a batch must never silently turn its spending into general expenses.
        modelBuilder.Entity<Expense>()
            .HasOne(e => e.Batch)
            .WithMany()
            .HasForeignKey(e => e.BatchId)
            .OnDelete(DeleteBehavior.Restrict);

        // Structured editorial content. Legacy posts stay mapped; the mirror table carries the
        // stable LegacyPostId so the one-time backfill can run repeatedly without duplicating.
        modelBuilder.Entity<NotificationRoutingRule>().HasKey(r => new { r.EventKey, r.Channel });
        modelBuilder.Entity<InAppNotification>().Property(n => n.ShowInPortal).HasDefaultValue(true).HasSentinel(true);
        modelBuilder.Entity<AppNotification>().Property(n => n.ShowInPortal).HasDefaultValue(true).HasSentinel(true);

        modelBuilder.Entity<ContentItem>()
            .HasIndex(c => c.Slug)
            .IsUnique();

        modelBuilder.Entity<ContentItem>()
            .HasIndex(c => c.LegacyPostId)
            .IsUnique();

        modelBuilder.Entity<ContentItem>()
            .HasIndex(c => new { c.Status, c.PublishAt });

        modelBuilder.Entity<ContentTag>()
            .HasIndex(c => c.Slug)
            .IsUnique();

        modelBuilder.Entity<ContentItemTag>()
            .HasKey(t => new { t.ContentItemId, t.ContentTagId });

        modelBuilder.Entity<ContentItemTag>()
            .HasOne(t => t.ContentItem)
            .WithMany(c => c.Tags)
            .HasForeignKey(t => t.ContentItemId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ContentItemTag>()
            .HasOne(t => t.ContentTag)
            .WithMany()
            .HasForeignKey(t => t.ContentTagId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ContentRead>()
            .HasKey(r => new { r.StudentId, r.ContentItemId });

        modelBuilder.Entity<ContentRead>()
            .HasOne<Student>()
            .WithMany()
            .HasForeignKey(r => r.StudentId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ContentRead>()
            .HasOne<ContentItem>()
            .WithMany()
            .HasForeignKey(r => r.ContentItemId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ContentRead>()
            .HasIndex(r => new { r.ContentItemId, r.ReadAt });

        // Notification templates, per-student preferences and the in-app inbox.
        modelBuilder.Entity<NotificationTemplate>()
            .HasIndex(t => new { t.Key, t.Channel, t.Language })
            .IsUnique();

        modelBuilder.Entity<NotificationPreference>()
            .HasKey(p => new { p.StudentId, p.NotificationType, p.Channel });

        modelBuilder.Entity<NotificationPreference>()
            .HasOne<Student>()
            .WithMany()
            .HasForeignKey(p => p.StudentId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<InAppNotification>()
            .HasOne<Student>()
            .WithMany()
            .HasForeignKey(n => n.StudentId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<InAppNotification>()
            .HasIndex(n => new { n.StudentId, n.DedupeKey })
            .IsUnique();

        modelBuilder.Entity<InAppNotification>()
            .HasIndex(n => new { n.StudentId, n.ReadAt });

        modelBuilder.Entity<StudentPushDevice>()
            .HasOne<Student>()
            .WithMany()
            .HasForeignKey(d => d.StudentId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<StudentPushDevice>()
            .HasIndex(d => d.Token)
            .IsUnique();

        modelBuilder.Entity<StudentPushDevice>()
            .HasIndex(d => new { d.StudentId, d.IsActive });

        modelBuilder.Entity<NumberSequence>()
            .HasKey(s => new { s.Name, s.Year });

        modelBuilder.Entity<NumberSequence>()
            .Property(s => s.Name)
            .HasMaxLength(50);

        modelBuilder.Entity<NumberSequence>()
            .ToTable("NumberSequences");

        // Database defaults mirror OtpPolicySchemaMigrationService so a row inserted outside EF
        // (or a table created by the migration instead of the service) carries usable values.
        var otpPolicy = modelBuilder.Entity<OtpPolicy>();
        otpPolicy.Property(p => p.OtpPolicyId).ValueGeneratedNever();
        otpPolicy.Property(p => p.CodeLength).HasDefaultValue(6);
        otpPolicy.Property(p => p.TtlMinutes).HasDefaultValue(5);
        otpPolicy.Property(p => p.MaxAttempts).HasDefaultValue(5);
        otpPolicy.Property(p => p.MaxSendsPerWindow).HasDefaultValue(5);
        otpPolicy.Property(p => p.WindowMinutes).HasDefaultValue(15);
        otpPolicy.Property(p => p.ResendCooldownSeconds).HasDefaultValue(60);
        otpPolicy.Property(p => p.GuestMaxSendsPerWindow).HasDefaultValue(5);
        otpPolicy.Property(p => p.GuestWindowMinutes).HasDefaultValue(15);
        otpPolicy.Property(p => p.GuestMaxSendsPerHour).HasDefaultValue(3);
        otpPolicy.Property(p => p.GuestMaxSendsPerHourPerIp).HasDefaultValue(0);
        otpPolicy.Property(p => p.GuestOtpSendingEnabled).HasDefaultValue(true);
    }
}

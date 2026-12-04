using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text.RegularExpressions;
using CampusGuard.Core;
using CampusGuard.Core.Application.Alerts;
using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Persons.Commands;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Configuration;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.Web.Configuration;
using CampusGuard.Web.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CampusGuard.Tests;

/// <summary>
/// SEC-1 commit 3a: roles, sessions and accounts. Every command a dashboard
/// user can send is refused on the server for a Viewer (one case per command)
/// and, when Admin-only, for an Operator; the role comes from the database at
/// send time, so a demoted, deactivated or re-passworded account with an old
/// cookie is refused; passwords follow the policy; the first administrator's
/// password is random and lives only in a restricted one-time file.
/// </summary>
public sealed class Sec1AuthorizationTests
{
    private static readonly Assembly CoreAssembly = typeof(IAuthorizedRequest).Assembly;

    // Requests the worker pipeline sends for itself; no signed-in user involved.
    private static readonly HashSet<string> PipelineCommands = new(StringComparer.Ordinal)
    {
        "RecordAccessEventCommand",
        "RecordCredentialScanCommand"
    };

    private static IEnumerable<Type> AuthorizedRequestTypes() =>
        CoreAssembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IAuthorizedRequest).IsAssignableFrom(t))
            .OrderBy(t => t.Name, StringComparer.Ordinal);

    public static TheoryData<string> AllAuthorizedRequests()
    {
        var data = new TheoryData<string>();
        foreach (var type in AuthorizedRequestTypes())
            data.Add(type.FullName!);
        return data;
    }

    public static TheoryData<string> AdminOnlyRequests()
    {
        var data = new TheoryData<string>();
        foreach (var type in AuthorizedRequestTypes().Where(t => RequestAuthorization.RequiredRole(t) == AccessControl.Admin))
            data.Add(type.FullName!);
        return data;
    }

    public static TheoryData<string> OperatorRequests()
    {
        var data = new TheoryData<string>();
        foreach (var type in AuthorizedRequestTypes().Where(t => RequestAuthorization.RequiredRole(t) == AccessControl.Operator))
            data.Add(type.FullName!);
        return data;
    }

    // ---------------------------------------------------------------- behavior

    [Theory]
    [MemberData(nameof(AllAuthorizedRequests))]
    public async Task Viewer_IsRefused_ForEveryAuthorizedRequest_AndTheRefusalIsAudited(string typeName)
    {
        var db = new MockFaceDatabase();
        var (ran, error) = await RunBehaviorAsync(typeName, new CurrentActor("viewer.one", AccessControl.Viewer), db);

        Assert.False(ran);
        var denied = Assert.IsType<AccessDeniedException>(error);
        Assert.Contains("role Viewer", denied.Reason);
        var row = Assert.Single(db.GetRecentAuditEntries(10), e => e.Action == AuditActions.AccessDenied);
        Assert.Equal("viewer.one", row.Username);
        Assert.StartsWith(CoreAssembly.GetType(typeName)!.Name, row.Target);
    }

    [Theory]
    [MemberData(nameof(AdminOnlyRequests))]
    public async Task Operator_IsRefused_ForAdminOnlyRequests(string typeName)
    {
        var db = new MockFaceDatabase();
        var (ran, error) = await RunBehaviorAsync(typeName, new CurrentActor("op.one", AccessControl.Operator), db);

        Assert.False(ran);
        Assert.IsType<AccessDeniedException>(error);

        var (adminRan, adminError) = await RunBehaviorAsync(typeName, new CurrentActor("admin.one", AccessControl.Admin), db);
        Assert.True(adminRan);
        Assert.Null(adminError);
    }

    [Theory]
    [MemberData(nameof(OperatorRequests))]
    public async Task Operator_MaySend_ScopedManagementRequests(string typeName)
    {
        var db = new MockFaceDatabase();
        var (ran, error) = await RunBehaviorAsync(typeName, new CurrentActor("op.one", AccessControl.Operator), db);

        if (typeof(IScopedRequest).IsAssignableFrom(CoreAssembly.GetType(typeName)))
        {
            // SEC-1 3b: the role passes; the scope then decides. An account the
            // database does not hold has an empty scope, so any named target is
            // refused (Sec1ScopeTests covers in-scope and out-of-scope accounts).
            if (error == null)
            {
                Assert.True(ran);
                return;
            }

            Assert.False(ran);
            var denied = Assert.IsType<AccessDeniedException>(error);
            Assert.StartsWith(RequestAuthorization.OutOfScope, denied.Reason);
            return;
        }

        Assert.Null(error);
        Assert.True(ran);
    }

    [Fact]
    public void D14_CampusWideRequests_AreAdminOnly()
    {
        foreach (string name in new[]
                 {
                     "SaveAlertRuleCommand", "AddPlateWatchEntryCommand", "DeletePlateWatchEntryCommand",
                     "SaveRegisteredVehicleCommand", "SetRegisteredVehicleStatusCommand",
                     "SaveUserCommand", "SaveUserScopeCommand", "SaveCameraCommand", "TestCameraStreamCommand",
                     "GetUserByUsernameQuery", "GetAuditEntriesQuery", "GetCameraCredentialUsernameQuery"
                 })
        {
            Assert.Equal(AccessControl.Admin, RequestAuthorization.RequiredRole(CoreType(name)));
        }
    }

    [Fact]
    public async Task NoAccountOrAPendingPasswordChange_IsRefused()
    {
        var anonymous = await RunBehaviorAsync(CoreType("AcknowledgeAlertCommand").FullName!, CurrentActor.Anonymous, new MockFaceDatabase());
        Assert.IsType<AccessDeniedException>(anonymous.Error);

        var pending = await RunBehaviorAsync(CoreType("AcknowledgeAlertCommand").FullName!,
            new CurrentActor("admin.one", AccessControl.Admin, PasswordChangePending: true), new MockFaceDatabase());
        var denied = Assert.IsType<AccessDeniedException>(pending.Error);
        Assert.Contains("password change pending", denied.Reason);
    }

    [Fact]
    public async Task ClaimedActorRole_AboveTheDatabaseRole_IsRefused()
    {
        var request = (IActorRoleRequest)RuntimeHelpers.GetUninitializedObject(CoreType("UpdateIncidentCommand"));
        SetBackingField(request, "ActorRole", AccessControl.Admin);

        string? reason = RequestAuthorization.DenialReason(request, new CurrentActor("op.one", AccessControl.Operator));

        Assert.NotNull(reason);
        Assert.Contains("claimed role Admin", reason);
        Assert.Null(RequestAuthorization.DenialReason(request, new CurrentActor("admin.one", AccessControl.Admin)));
    }

    [Fact]
    public void PipelineCommands_AreNotAuthorizedRequests_AndRunWithoutAnActor()
    {
        foreach (string name in PipelineCommands)
            Assert.Null(RequestAuthorization.RequiredRole(CoreType(name)));
    }

    [Fact]
    public async Task Dispatcher_WithoutAnActor_RefusesAuthorizedRequests_AndTheWorkerSystemActorPasses()
    {
        var db = new MockFaceDatabase();
        db.SaveAlertRule(new AlertRule { RuleKey = "SpoofAttempt", DisplayName = "Spoof attempt", Enabled = true, CooldownMinutes = 10 });
        var rule = db.GetAlertRules().First();
        var command = new SaveAlertRuleCommand(
            new AlertRuleDto(rule.Id, rule.RuleKey, rule.DisplayName, !rule.Enabled, rule.Recipients, rule.CooldownMinutes, rule.ThresholdMinutes),
            "admin.one");

        using (var plain = BuildCore(db, actor: null))
        {
            var mediator = plain.GetRequiredService<IMediator>();
            await Assert.ThrowsAsync<AccessDeniedException>(() => mediator.Send(command));
            Assert.Equal(rule.Enabled, db.GetAlertRules().First(r => r.Id == rule.Id).Enabled);
        }

        using (var worker = BuildCore(db, new SystemActor()))
        {
            await worker.GetRequiredService<IMediator>().Send(command);
            Assert.Equal(!rule.Enabled, db.GetAlertRules().First(r => r.Id == rule.Id).Enabled);
        }
    }

    [Fact]
    public void TargetId_ReadsOnlyNumbers()
    {
        var acknowledge = (IAuthorizedRequest)Activator.CreateInstance(CoreType("AcknowledgeAlertCommand"), 42, "secret-looking-name")!;
        Assert.Equal("AlertId=42", RequestAuthorization.TargetId(acknowledge));
    }

    [Fact]
    public void EveryCommandSentFromTheWeb_IsAnAuthorizedRequest()
    {
        string web = Path.Combine(RepoRoot(), "CampusGuard.Web");
        var sent = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string file in Directory.EnumerateFiles(web, "*.*", SearchOption.AllDirectories)
                     .Where(f => (f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal)) &&
                                 !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) &&
                                 !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)))
        {
            foreach (Match m in Regex.Matches(File.ReadAllText(file), @"new\s+([A-Z][A-Za-z0-9]+Command)\s*[\(\{]"))
                sent.Add(m.Groups[1].Value);
        }

        var requestTypes = CoreAssembly.GetTypes()
            .Where(t => t.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequest<>)))
            .ToDictionary(t => t.Name, StringComparer.Ordinal);
        sent.RemoveWhere(name => !requestTypes.ContainsKey(name));   // e.g. SqliteCommand

        Assert.NotEmpty(sent);
        var unguarded = sent
            .Where(name => !PipelineCommands.Contains(name))
            .Where(name => RequestAuthorization.RequiredRole(requestTypes[name]) == null)
            .ToList();
        Assert.Empty(unguarded);

        // And every command type in Core is either authorized or a known pipeline command.
        var stray = CoreAssembly.GetTypes()
            .Where(t => t.IsClass && t.Name.EndsWith("Command", StringComparison.Ordinal) &&
                        t.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequest<>)))
            .Where(t => !typeof(IAuthorizedRequest).IsAssignableFrom(t) && !PipelineCommands.Contains(t.Name))
            .Select(t => t.Name)
            .ToList();
        Assert.Empty(stray);
    }

    // ------------------------------------------------------ handler-level rules

    [Fact]
    public async Task D16_NobodyChangesTheirOwnRoleOrDeactivatesThemself()
    {
        var db = new MockFaceDatabase();
        db.SaveUser(new User { Username = "root.admin", Role = AccessControl.Admin, IsActive = true, PasswordHash = "h" });
        db.SaveUser(new User { Username = "second.admin", Role = AccessControl.Admin, IsActive = true, PasswordHash = "h" });
        var handler = new SaveUserCommandHandler(db);
        User Copy(string name) => CopyOf(db.GetUserByUsername(name)!);

        var demote = Copy("root.admin");
        demote.Role = AccessControl.Viewer;
        await Assert.ThrowsAsync<AccessDeniedException>(() => handler.Handle(new SaveUserCommand(demote, "root.admin"), default));

        var deactivate = Copy("root.admin");
        deactivate.IsActive = false;
        await Assert.ThrowsAsync<AccessDeniedException>(() => handler.Handle(new SaveUserCommand(deactivate, "ROOT.ADMIN"), default));
        Assert.True(db.GetUserByUsername("root.admin")!.IsActive);

        // Another administrator may.
        Assert.True(await handler.Handle(new SaveUserCommand(deactivate, "second.admin"), default) > 0);
        Assert.False(db.GetUserByUsername("root.admin")!.IsActive);
    }

    [Theory]
    [InlineData("Blacklist")]
    [InlineData("VIP")]
    public async Task D14_BlacklistAndVipEnrollment_RequiresAnAdministrator(string category)
    {
        var db = new MockFaceDatabase();
        db.SaveUser(new User { Username = "op.enroll", Role = AccessControl.Operator, IsActive = true, PasswordHash = "h" });
        string root = TestTempRoot.NewDirectory("sec1-enroll");
        try
        {
            var handler = new EnrollPersonWithPhotosCommandHandler(db, new NoScreening(), new RecognitionOptions { EnrollmentScreeningThreshold = 0 });
            var command = new EnrollPersonWithPhotosCommand(
                "Sec One", "SEC1-VIP-01", "Student", category,
                new[] { new UploadedPhoto("a.jpg", new byte[] { 1, 2, 3 }) }, root, CreatedByUsername: "op.enroll");

            await Assert.ThrowsAsync<AccessDeniedException>(() => handler.Handle(command, default));
            Assert.DoesNotContain(db.GetPersons(), p => p.RegistrationNo == "SEC1-VIP-01");
        }
        finally
        {
            TestTempRoot.TryDelete(root);
        }
    }

    [Fact]
    public async Task EnrollIntoAnExistingPerson_UnknownCreator_IsRefused()
    {
        var db = new MockFaceDatabase();
        db.SavePerson(new Person { Name = "Sec Existing", RegistrationNo = "SEC1-EX-01", PersonType = "Student", Status = "Active" });
        string root = TestTempRoot.NewDirectory("sec1-enroll");
        try
        {
            var handler = new EnrollPersonWithPhotosCommandHandler(db, new NoScreening(), new RecognitionOptions { EnrollmentScreeningThreshold = 0 });
            var command = new EnrollPersonWithPhotosCommand(
                "Sec Existing", "SEC1-EX-01", "Student", "Normal",
                new[] { new UploadedPhoto("a.jpg", new byte[] { 1, 2, 3 }) }, root, CreatedByUsername: "no.such.account");

            var error = await Assert.ThrowsAsync<ArgumentException>(() => handler.Handle(command, default));
            Assert.Contains("outside your control room's scope", error.Message);
        }
        finally
        {
            TestTempRoot.TryDelete(root);
        }
    }

    // ------------------------------------------------------------- sessions

    [Fact]
    public void Session_IsCheckedAgainstTheDatabase_RoleChangeRefreshes_OtherChangesEndIt()
    {
        var db = new MockFaceDatabase();
        db.SaveUser(new User { Username = "op.session", DisplayName = "Op", Role = AccessControl.Operator, IsActive = true, PasswordHash = "hash-1" });
        var principal = AccountSession.CreatePrincipal(CopyOf(db.GetUserByUsername("op.session")!));

        Assert.Equal(SessionVerdictKind.Valid, AccountSession.Evaluate(principal, db.GetUserByUsername("op.session")).Kind);

        db.GetUserByUsername("op.session")!.Role = AccessControl.Viewer;
        Assert.Equal(SessionVerdictKind.Refresh, AccountSession.Evaluate(principal, db.GetUserByUsername("op.session")).Kind);

        db.GetUserByUsername("op.session")!.IsActive = false;
        Assert.Equal("account deactivated", AccountSession.Evaluate(principal, db.GetUserByUsername("op.session")).Reason);

        db.GetUserByUsername("op.session")!.IsActive = true;
        db.GetUserByUsername("op.session")!.PasswordHash = "hash-2";
        Assert.Equal("password changed", AccountSession.Evaluate(principal, db.GetUserByUsername("op.session")).Reason);

        var replaced = CopyOf(db.GetUserByUsername("op.session")!);
        replaced.Id += 100;
        Assert.Equal("account replaced", AccountSession.Evaluate(principal, replaced).Reason);
        Assert.Equal("account not found", AccountSession.Evaluate(principal, null).Reason);
    }

    [Fact]
    public async Task DemotedOrDeactivatedAccount_WithAnOldAdminCookie_IsRefused()
    {
        var db = new MockFaceDatabase();
        db.SaveUser(new User { Username = "stale.admin", DisplayName = "S", Role = AccessControl.Admin, IsActive = true, PasswordHash = "h" });
        var oldCookie = AccountSession.CreatePrincipal(CopyOf(db.GetUserByUsername("stale.admin")!));
        string adminOnly = CoreType("SaveUserCommand").FullName!;
        string operatorLevel = CoreType("AcknowledgeAlertCommand").FullName!;

        Assert.Null((await RunBehaviorAsync(adminOnly, AccountSession.ResolveActor(oldCookie, db), db)).Error);

        db.GetUserByUsername("stale.admin")!.Role = AccessControl.Viewer;
        var demoted = AccountSession.ResolveActor(oldCookie, db);
        Assert.Equal(AccessControl.Viewer, demoted.Role);
        Assert.IsType<AccessDeniedException>((await RunBehaviorAsync(adminOnly, demoted, db)).Error);
        Assert.IsType<AccessDeniedException>((await RunBehaviorAsync(operatorLevel, demoted, db)).Error);

        db.GetUserByUsername("stale.admin")!.Role = AccessControl.Admin;
        db.GetUserByUsername("stale.admin")!.IsActive = false;
        var deactivated = AccountSession.ResolveActor(oldCookie, db);
        Assert.Equal(string.Empty, deactivated.Role);
        Assert.IsType<AccessDeniedException>((await RunBehaviorAsync(adminOnly, deactivated, db)).Error);
    }

    [Fact]
    public async Task CircuitContext_TakesTheRoleFromTheDatabase_NotTheCookie()
    {
        var db = new MockFaceDatabase();
        db.SaveUser(new User { Username = "ctx.user", DisplayName = "C", Role = AccessControl.Admin, IsActive = true, PasswordHash = "h" });
        var principal = AccountSession.CreatePrincipal(CopyOf(db.GetUserByUsername("ctx.user")!));
        db.GetUserByUsername("ctx.user")!.Role = AccessControl.Viewer;

        var auth = new FixedAuthenticationState(principal);
        using var scope = new CurrentUserScopeService(auth, new ScopeOnlyMediator(), new WebCurrentActor(auth, new HttpContextAccessor(), db));
        var ctx = await scope.GetAsync();

        Assert.Equal(AccessControl.Viewer, ctx.Role);
        Assert.False(ctx.CanManage);
    }

    [Fact]
    public void CookieCheck_IsDue_AfterTheInterval_OrAfterAnAccountChange()
    {
        var clock = new ManualClock(DateTimeOffset.Parse("2026-12-04T08:00:00Z"));
        var events = new UserSecurityEvents(clock);
        var settings = new AuthSecuritySettings();
        var properties = AccountSession.NewSignInProperties(clock.GetUtcNow());

        Assert.Equal(5, settings.CookieRevalidationMinutes);
        Assert.Equal(1, settings.CircuitRevalidationMinutes);
        Assert.False(AccountSession.IsCheckDue(properties, "op", clock.GetUtcNow(), settings, events));

        clock.Advance(TimeSpan.FromMinutes(2));
        events.Touch("OP");
        Assert.True(AccountSession.IsCheckDue(properties, "op", clock.GetUtcNow(), settings, events));

        // A session issued after the change is not re-checked because of it.
        clock.Advance(TimeSpan.FromSeconds(1));
        var fresh = AccountSession.NewSignInProperties(clock.GetUtcNow());
        Assert.False(AccountSession.IsCheckDue(fresh, "op", clock.GetUtcNow(), settings, events));
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True(AccountSession.IsCheckDue(fresh, "op", clock.GetUtcNow(), settings, events));
        Assert.True(AccountSession.IsCheckDue(new AuthenticationProperties(), "op", clock.GetUtcNow(), settings, events));
    }

    [Fact]
    public void Circuit_EndsWhenTheAccountChanges_AndMarksItForTheCookieCheck()
    {
        var db = new MockFaceDatabase();
        db.SaveUser(new User { Username = "live.op", DisplayName = "L", Role = AccessControl.Operator, IsActive = true, PasswordHash = "h" });
        var principal = AccountSession.CreatePrincipal(CopyOf(db.GetUserByUsername("live.op")!));
        var clock = new ManualClock(DateTimeOffset.Parse("2026-12-04T08:00:00Z"));
        var events = new UserSecurityEvents(clock);

        Assert.True(AccountSession.KeepCircuit(principal, db, events, NullLogger.Instance));
        Assert.False(events.ChangedSince("live.op", clock.GetUtcNow().AddMinutes(-1)));

        db.GetUserByUsername("live.op")!.Role = AccessControl.Viewer;
        Assert.False(AccountSession.KeepCircuit(principal, db, events, NullLogger.Instance));
        Assert.True(events.ChangedSince("live.op", clock.GetUtcNow()));
    }

    [Fact]
    public void MustChangePassword_GateServesOnlyTheChangePage_AndSignInOut()
    {
        var user = new User { Id = 3, Username = "fresh", DisplayName = "F", Role = AccessControl.Admin, IsActive = true, MustChangePassword = true, PasswordHash = "h" };
        var pending = AccountSession.CreatePrincipal(user);
        user.MustChangePassword = false;
        var normal = AccountSession.CreatePrincipal(user);

        Assert.Equal(PasswordChangeGate.Decision.RedirectToChangePassword, PasswordChangeGate.Decide(pending, "/", "GET", true));
        Assert.Equal(PasswordChangeGate.Decision.RedirectToChangePassword, PasswordChangeGate.Decide(pending, "/enrollment-photo/4", "GET", true));
        Assert.Equal(PasswordChangeGate.Decision.Forbid, PasswordChangeGate.Decide(pending, "/attendance.csv", "POST", true));
        Assert.Equal(PasswordChangeGate.Decision.Allow, PasswordChangeGate.Decide(pending, "/change-password", "GET", true));
        Assert.Equal(PasswordChangeGate.Decision.Allow, PasswordChangeGate.Decide(pending, "/_blazor/negotiate", "POST", true));
        Assert.Equal(PasswordChangeGate.Decision.Allow, PasswordChangeGate.Decide(pending, "/logout", "POST", true));
        Assert.Equal(PasswordChangeGate.Decision.Allow, PasswordChangeGate.Decide(pending, "/app.css", "GET", false));
        Assert.Equal(PasswordChangeGate.Decision.Allow, PasswordChangeGate.Decide(normal, "/", "GET", true));
        Assert.Equal(PasswordChangeGate.Decision.Allow, PasswordChangeGate.Decide(new ClaimsPrincipal(new ClaimsIdentity()), "/", "GET", true));
    }

    // ------------------------------------------------------------- passwords

    [Fact]
    public void PasswordPolicy_Is12To128_NotTheUsername_NoCompositionRules()
    {
        Assert.Equal(12, PasswordPolicy.MinLength);
        Assert.Equal(128, PasswordPolicy.MaxLength);
        Assert.NotNull(PasswordPolicy.Validate("short-11-ch", "someone"));
        Assert.Null(PasswordPolicy.Validate("twelve chars", "someone"));
        Assert.Null(PasswordPolicy.Validate(new string('a', 128), "someone"));
        Assert.NotNull(PasswordPolicy.Validate(new string('a', 129), "someone"));
        Assert.NotNull(PasswordPolicy.Validate("Long.Username", "long.username"));
        Assert.False(PasswordPolicy.IsLegacyDefault("twelve chars"));

        for (int i = 0; i < 20; i++)
        {
            string generated = PasswordPolicy.GenerateTemporary();
            Assert.Null(PasswordPolicy.Validate(generated, "admin"));
            Assert.Equal(16, generated.Length);
        }
    }

    [Fact]
    public void NoDefaultPasswordLiteral_RemainsInTheSource()
    {
        string root = RepoRoot();
        string[] extensions = { ".cs", ".razor", ".json", ".ps1", ".md", ".js", ".txt", ".yml", ".yaml" };
        var hits = new List<string>();
        foreach (string file in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
        {
            string sep = Path.DirectorySeparatorChar.ToString();
            if (!extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase) ||
                file.Contains(sep + "bin" + sep) || file.Contains(sep + "obj" + sep) ||
                file.Contains(sep + ".git" + sep) || file.Contains(sep + "node_modules" + sep))
                continue;

            foreach (Match token in Regex.Matches(File.ReadAllText(file), "[^\\s\"'`<>(){}\\[\\],;=|]{12}"))
            {
                if (PasswordPolicy.IsLegacyDefault(token.Value))
                    hits.Add(Path.GetRelativePath(root, file));
            }
        }

        Assert.Empty(hits);
    }

    [Fact]
    public void SignIn_AcceptsAPasswordThatNeedsRehashing_AndStoresTheCurrentFormat()
    {
        var db = new MockFaceDatabase();
        const string password = "rehash test password";
        var user = new User { Username = "legacy.hash", DisplayName = "L", Role = AccessControl.Operator, IsActive = true };
        user.PasswordHash = new PasswordHasher<User>(Options.Create(new PasswordHasherOptions
            { CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV2 })).HashPassword(user, password);
        db.SaveUser(user);
        Assert.Equal(PasswordVerificationResult.SuccessRehashNeeded,
            new PasswordHasher<User>().VerifyHashedPassword(user, user.PasswordHash, password));

        var attempt = NewSignIn(db).Verify("legacy.hash", password);

        Assert.True(attempt.Succeeded);
        var stored = db.GetUserByUsername("legacy.hash")!;
        Assert.Equal(PasswordVerificationResult.Success,
            new PasswordHasher<User>().VerifyHashedPassword(stored, stored.PasswordHash, password));
        Assert.False(stored.MustChangePassword);
    }

    [Theory]
    [InlineData("weak.user", "only8chr")]
    [InlineData("same.as.username", "Same.As.Username")]
    public void SignIn_PasswordFailingThePolicy_SetsMustChange_AndTheAuditHoldsNoPassword(string username, string password)
    {
        var db = new MockFaceDatabase();
        var user = new User { Username = username, DisplayName = "W", Role = AccessControl.Operator, IsActive = true };
        user.PasswordHash = new PasswordHasher<User>().HashPassword(user, password);
        db.SaveUser(user);

        var attempt = NewSignIn(db).Verify(username, password);

        Assert.True(attempt.Succeeded);
        Assert.True(db.GetUserByUsername(username)!.MustChangePassword);
        Assert.Contains(db.GetRecentAuditEntries(20), e => e.Action == AuditActions.PasswordChangeRequired && e.Target == username);
        AssertNoSecret(db, password);
    }

    [Fact]
    public void SignIn_Failures_KeepOnePublicMessage()
    {
        var db = new MockFaceDatabase();
        var user = new User { Username = "inactive.one", DisplayName = "I", Role = AccessControl.Viewer, IsActive = false };
        user.PasswordHash = new PasswordHasher<User>().HashPassword(user, "inactive password");
        db.SaveUser(user);
        var signIn = NewSignIn(db);

        Assert.Equal(AccountSignIn.InvalidCredentials, signIn.Verify("inactive.one", "inactive password").Error);
        Assert.Equal(AccountSignIn.InvalidCredentials, signIn.Verify("inactive.one", "wrong password!").Error);
        Assert.Equal(AccountSignIn.InvalidCredentials, signIn.Verify("nobody.here", "whatever password").Error);
    }

    [Fact]
    public void PasswordChange_EnforcesThePolicy_EndsOtherSessions_AndRemovesTheInitialAdminFile()
    {
        var db = new MockFaceDatabase();
        var user = new User { Username = "admin", DisplayName = "A", Role = AccessControl.Admin, IsActive = true, MustChangePassword = true };
        const string current = "one-time initial pw";
        user.PasswordHash = new PasswordHasher<User>(Options.Create(new PasswordHasherOptions
            { CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV2 })).HashPassword(user, current);
        db.SaveUser(user);
        var oldSession = AccountSession.CreatePrincipal(CopyOf(db.GetUserByUsername("admin")!));

        string folder = TestTempRoot.NewDirectory("sec1-initial-admin");
        try
        {
            var file = new InitialAdminPasswordFile(folder);
            Assert.True(file.TryWrite("admin", current, DateTime.UtcNow, out _));
            var clock = new ManualClock(DateTimeOffset.UtcNow);
            var events = new UserSecurityEvents(clock);
            var change = new AccountPasswordChange(db, events, file, NullLogger<AccountPasswordChange>.Instance);

            Assert.NotNull(change.Change("admin", current, "too short", "too short").Error);
            Assert.NotNull(change.Change("admin", current, "ADMIN", "ADMIN").Error);
            Assert.Equal("Current password is incorrect.", change.Change("admin", "not the password", "a fine new password", "a fine new password").Error);
            Assert.True(File.Exists(file.FilePath));

            var outcome = change.Change("admin", current, "a fine new password", "a fine new password");

            Assert.True(outcome.Succeeded);
            var stored = db.GetUserByUsername("admin")!;
            Assert.False(stored.MustChangePassword);
            Assert.True(events.ChangedSince("admin", clock.GetUtcNow()));
            Assert.Equal("password changed", AccountSession.Evaluate(oldSession, stored).Reason);
            Assert.False(File.Exists(file.FilePath));
            Assert.Contains(db.GetRecentAuditEntries(20), e => e.Action == AuditActions.PasswordChanged);
            Assert.Contains(db.GetRecentAuditEntries(20), e => e.Action == AuditActions.InitialAdminPasswordFileRemoved);
            AssertNoSecret(db, current);
            AssertNoSecret(db, "a fine new password");
        }
        finally
        {
            TestTempRoot.TryDelete(folder);
        }
    }

    [Fact]
    public void InitialAdmin_OnlyOnAnEmptyDatabase_RandomPassword_InARestrictedFile_NeverLogged()
    {
        string folder = Path.Combine(TestTempRoot.NewDirectory("sec1-seed"), "initial-admin");
        try
        {
            var db = new MockFaceDatabase();
            var file = new InitialAdminPasswordFile(folder);
            var logger = new ListLogger();

            Assert.Equal(InitialAdminSeedResult.Created, InitialAdminAccount.SeedIfEmpty(db, file, logger));

            var admin = Assert.Single(db.GetUsers());
            Assert.Equal("admin", admin.Username);
            Assert.True(admin.MustChangePassword);
            string password = File.ReadAllLines(file.FilePath!)
                .Single(line => line.StartsWith("Password: ", StringComparison.Ordinal))["Password: ".Length..];
            Assert.Null(PasswordPolicy.Validate(password, "admin"));
            Assert.Equal(20, password.Length);
            Assert.Equal(PasswordVerificationResult.Success,
                new PasswordHasher<User>().VerifyHashedPassword(admin, admin.PasswordHash, password));
            Assert.DoesNotContain(logger.Messages, m => m.Contains(password, StringComparison.Ordinal));
            AssertNoSecret(db, password);

            if (OperatingSystem.IsWindows())
                AssertOwnerAndSystemOnly(file.FilePath!, folder);

            // Never again once an account exists.
            Assert.Equal(InitialAdminSeedResult.NotNeeded, InitialAdminAccount.SeedIfEmpty(db, file, logger));
            Assert.Single(db.GetUsers());

            // Production without the setting: no account, and nothing written.
            var empty = new MockFaceDatabase();
            Assert.Equal(InitialAdminSeedResult.NotConfigured,
                InitialAdminAccount.SeedIfEmpty(empty, new InitialAdminPasswordFile(null), logger));
            Assert.Empty(empty.GetUsers());
        }
        finally
        {
            TestTempRoot.TryDelete(Path.GetDirectoryName(folder));
        }
    }

    // --------------------------------------------------------- wiring (source)

    [Fact]
    public void Web_WiresRevalidation_TheGate_AntiforgeryOrder_AndAdminOnlyAnprEndpoints()
    {
        string program = RepoText("CampusGuard.Web", "Program.cs");

        Assert.Contains("options.Events.OnValidatePrincipal = AccountSession.ValidateCookieAsync;", program);
        Assert.Contains("RevalidatingAccountStateProvider>();", program);
        Assert.Contains("AddScoped<ICurrentActor, WebCurrentActor>();", program);
        int authorization = program.IndexOf("app.UseAuthorization();", StringComparison.Ordinal);
        Assert.True(authorization > 0);
        Assert.True(program.IndexOf("app.UsePasswordChangeGate();", StringComparison.Ordinal) > authorization);
        Assert.True(program.IndexOf("app.UseAntiforgery();", StringComparison.Ordinal) > authorization);
        Assert.Contains("antiforgery.IsRequestValidAsync(httpContext)", program);
        Assert.DoesNotContain("RequireRole(\"Admin\", \"Operator\")", program);
        Assert.Equal(3, Regex.Matches(program,
            @"MapGet\(""/anpr-[^""]+""[\s\S]*?\}\)\.RequireAuthorization\(policy => policy\.RequireRole\(""Admin""\)\);").Count);
        Assert.Contains("<AntiforgeryToken />", RepoText("CampusGuard.Web", "Components", "Layout", "MainLayout.razor"));

        string routes = RepoText("CampusGuard.Web", "Components", "Routes.razor");
        Assert.Contains("<MustChangePasswordGate PageType=\"routeData.PageType\">", routes);
        Assert.DoesNotContain("PasswordChangeRedirector", routes);

        Assert.Contains("ICurrentActor,", RepoText("CampusGuard.VisionWorker", "Program.cs"));
        Assert.Contains("SystemActor>();", RepoText("CampusGuard.VisionWorker", "Program.cs"));
    }

    [Fact]
    public void D14_D15_PagesFollowTheRoleDecisions()
    {
        Assert.Contains("@attribute [Authorize(Roles = \"Admin,Operator\")]", RepoText("CampusGuard.Web", "Components", "Pages", "SystemLogs.razor"));
        Assert.Contains("@attribute [Authorize(Roles = \"Admin\")]", RepoText("CampusGuard.Web", "Components", "Pages", "AnprDataset.razor"));
        Assert.Contains("@attribute [Authorize(Roles = \"Admin\")]", RepoText("CampusGuard.Web", "Components", "Pages", "AnprReadiness.razor"));

        string persons = RepoText("CampusGuard.Web", "Components", "Pages", "Persons.razor");
        Assert.Contains("private bool CanUseFaceCompare => _ctx.CanManage;", persons);
        Assert.Equal(3, Regex.Matches(persons, @"if \(!CanUseFaceCompare\)\s+return;").Count);

        string alerts = RepoText("CampusGuard.Web", "Components", "Pages", "Alerts.razor");
        Assert.Contains("_canEditRules = (await ScopeService.GetAsync()).IsAdmin;", alerts);

        string vehicles = RepoText("CampusGuard.Web", "Components", "Pages", "Vehicles.razor");
        Assert.Contains("private bool CanManageRegistry => _ctx.IsAdmin;", vehicles);
        Assert.DoesNotContain("_ctx.CanManage", vehicles);

        string users = RepoText("CampusGuard.Web", "Components", "Pages", "Users.razor");
        Assert.Contains("PasswordPolicy.GenerateTemporary()", users);
        Assert.DoesNotContain("_defaultPassword", users);
    }

    // ---------------------------------------------------------------- helpers

    private static Type CoreType(string name) =>
        CoreAssembly.GetTypes().Single(t => t.Name == name);

    private static async Task<(bool Ran, Exception? Error)> RunBehaviorAsync(string typeName, CurrentActor actor, IFaceDatabase db)
    {
        Type requestType = CoreAssembly.GetType(typeName, throwOnError: true)!;
        Type responseType = requestType.GetInterfaces()
            .Single(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequest<>))
            .GetGenericArguments()[0];
        object request = RuntimeHelpers.GetUninitializedObject(requestType);

        var method = typeof(Sec1AuthorizationTests)
            .GetMethod(nameof(RunTypedAsync), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(requestType, responseType);
        return await (Task<(bool, Exception?)>)method.Invoke(null, new[] { request, actor, db })!;
    }

    private static async Task<(bool, Exception?)> RunTypedAsync<TRequest, TResponse>(TRequest request, CurrentActor actor, IFaceDatabase db)
        where TRequest : notnull
    {
        using var services = new ServiceCollection()
            .AddSingleton<ICurrentActor>(new FixedActor(actor))
            .AddSingleton(db)
            .BuildServiceProvider();
        var behavior = new AuthorizationBehavior<TRequest, TResponse>(
            services, NullLogger<AuthorizationBehavior<TRequest, TResponse>>.Instance);
        bool ran = false;
        try
        {
            await behavior.Handle(request, () =>
            {
                ran = true;
                return Task.FromResult(default(TResponse)!);
            }, CancellationToken.None);
            return (ran, null);
        }
        catch (Exception ex)
        {
            return (ran, ex);
        }
    }

    private static ServiceProvider BuildCore(IFaceDatabase db, ICurrentActor? actor)
    {
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(db);
        services.AddApplicationServices();
        if (actor != null)
            services.AddSingleton(actor);
        return services.BuildServiceProvider();
    }

    private static AccountSignIn NewSignIn(IFaceDatabase db) =>
        new(db, new LoginThrottleService(Options.Create(new AuthSecuritySettings())), NullLogger<AccountSignIn>.Instance);

    private static User CopyOf(User u) => new()
    {
        Id = u.Id, Username = u.Username, DisplayName = u.DisplayName, Role = u.Role, IsActive = u.IsActive,
        MustChangePassword = u.MustChangePassword, PasswordHash = u.PasswordHash, CreatedUtc = u.CreatedUtc,
        LastLoginUtc = u.LastLoginUtc
    };

    private static void AssertNoSecret(IFaceDatabase db, string secret)
    {
        foreach (var entry in db.GetRecentAuditEntries(500))
        {
            Assert.DoesNotContain(secret, entry.Username ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, entry.Target ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, entry.Details ?? string.Empty, StringComparison.Ordinal);
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void AssertOwnerAndSystemOnly(string file, string folder)
    {
        var self = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var system = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null);
        foreach (var security in new System.Security.AccessControl.FileSystemSecurity[]
                 {
                     new FileInfo(file).GetAccessControl(),
                     new DirectoryInfo(folder).GetAccessControl()
                 })
        {
            Assert.True(security.AreAccessRulesProtected);
            var sids = security.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier))
                .Cast<System.Security.AccessControl.FileSystemAccessRule>()
                .Select(r => r.IdentityReference.Value)
                .Distinct()
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToList();
            Assert.Equal(new[] { self.Value, system.Value }.OrderBy(s => s, StringComparer.Ordinal), sids);
        }
    }

    private static void SetBackingField(object target, string property, object value)
    {
        var field = target.GetType().GetField($"<{property}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!;
        field.SetValue(target, value);
    }

    private static string RepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "CampusGuard.slnx")))
            current = current.Parent;
        Assert.NotNull(current);
        return current!.FullName;
    }

    private static string RepoText(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { RepoRoot() }.Concat(parts).ToArray()));

    private sealed class FixedActor(CurrentActor actor) : ICurrentActor
    {
        public Task<CurrentActor> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(actor);
    }

    private sealed class NoScreening : IEnrollmentScreeningService
    {
        public EnrollmentScreeningResult Screen(IReadOnlyList<UploadedPhoto> photos, int? excludePersonId) =>
            throw new InvalidOperationException("screening is off in these tests");
    }

    private sealed class FixedAuthenticationState(ClaimsPrincipal user) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(user));
    }

    private sealed class ScopeOnlyMediator : IMediator
    {
        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            request is GetUserScopeQuery
                ? Task.FromResult((TResponse)(object)UserScope.Empty)
                : throw new InvalidOperationException(request.GetType().Name);
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now = _now.Add(by);
    }

    private sealed class ListLogger : ILogger
    {
        public List<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}

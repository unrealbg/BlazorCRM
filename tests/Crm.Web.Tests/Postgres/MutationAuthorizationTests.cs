namespace Crm.Web.Tests.Postgres
{
    using System.Net;
    using System.Net.Http.Json;
    using System.Text;
    using System.Text.Json;
    using System.Text.RegularExpressions;
    using Crm.Application.Common.Behaviors;
    using Crm.Application.Common.Multitenancy;
    using Crm.Application.Files;
    using Crm.Application.Services;
    using Crm.Domain.Entities;
    using Crm.Domain.Enums;
    using Crm.Infrastructure.Seeding;
    using Crm.Web.Components;
    using Crm.Web.Components.Pages;
    using Crm.Web.Infrastructure;
    using Microsoft.AspNetCore.Components.Forms;
    using Microsoft.AspNetCore.Routing;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.DependencyInjection;
    using static TwoTenants;

    /// <summary>
    /// Every way to change tenant data, tried by users who may not. The user interface is bypassed: services,
    /// component handlers and API endpoints are called directly.
    /// </summary>
    [Collection(PostgresCollection.Name)]
    public class MutationAuthorizationTests(TwoTenants data)
    {
        private PostgresApp App => data.App;

        // ---- Services, as called by components, commands and API endpoints ----

        internal static readonly Dictionary<string, Func<IServiceProvider, Target, Task>> ServiceWrites = new()
        {
            ["ICompanyService.UpsertAsync"] = (s, t) => s.GetRequiredService<ICompanyService>().UpsertAsync(new Company { Id = t.Company.Id, TenantId = t.Company.TenantId, Name = "Changed" }),
            ["ICompanyService.BulkAddTagAsync"] = (s, t) => s.GetRequiredService<ICompanyService>().BulkAddTagAsync([t.Company.Id], "changed"),
            ["ICompanyService.ImportCsvAsync"] = (s, _) => s.GetRequiredService<ICompanyService>().ImportCsvAsync(Csv("Name,Industry\nImported,x")),
            ["ICompanyService.DeleteAsync"] = (s, t) => s.GetRequiredService<ICompanyService>().DeleteAsync(t.Company.Id),
            ["IContactService.UpsertAsync"] = (s, t) => s.GetRequiredService<IContactService>().UpsertAsync(new Contact { Id = t.Contact.Id, TenantId = t.Contact.TenantId, FirstName = "Changed", LastName = "x" }),
            ["IContactService.BulkAddTagAsync"] = (s, t) => s.GetRequiredService<IContactService>().BulkAddTagAsync([t.Contact.Id], "changed"),
            ["IContactService.ImportCsvAsync"] = (s, _) => s.GetRequiredService<IContactService>().ImportCsvAsync(Csv("First,Last\nImported,x")),
            ["IContactService.DeleteAsync"] = (s, t) => s.GetRequiredService<IContactService>().DeleteAsync(t.Contact.Id),
            ["IDealService.UpsertAsync"] = (s, t) => s.GetRequiredService<IDealService>().UpsertAsync(t.ChangedDeal()),
            ["IDealService.MoveToStageAsync"] = (s, t) => s.GetRequiredService<IDealService>().MoveToStageAsync(t.Deal.Id, t.NextStage.Id),
            ["IDealService.ChangeOwnerAsync"] = (s, t) => s.GetRequiredService<IDealService>().ChangeOwnerAsync(t.Deal.Id, t.UserId),
            ["IDealService.DeleteAsync"] = (s, t) => s.GetRequiredService<IDealService>().DeleteAsync(t.Deal.Id),
            ["IActivityService.UpsertAsync"] = (s, t) => s.GetRequiredService<IActivityService>().UpsertAsync(new Activity { Id = t.Activity.Id, TenantId = t.Activity.TenantId, Notes = "Changed" }),
            ["IActivityService.DeleteAsync"] = (s, t) => s.GetRequiredService<IActivityService>().DeleteAsync(t.Activity.Id),
            ["ITaskService.UpsertAsync"] = (s, t) => s.GetRequiredService<ITaskService>().UpsertAsync(new TaskItem { Id = t.Task.Id, TenantId = t.Task.TenantId, Title = "Changed" }),
            ["ITaskService.DeleteAsync"] = (s, t) => s.GetRequiredService<ITaskService>().DeleteAsync(t.Task.Id),
            ["IPipelineService.UpsertPipelineAsync"] = (s, t) => s.GetRequiredService<IPipelineService>().UpsertPipelineAsync(new Pipeline { Id = t.Pipeline.Id, TenantId = t.Pipeline.TenantId, Name = "Changed" }),
            ["IPipelineService.UpsertStageAsync"] = (s, t) => s.GetRequiredService<IPipelineService>().UpsertStageAsync(new Stage { Name = "Added", Order = 9, PipelineId = t.Pipeline.Id }),
            ["IPipelineService.DeletePipelineAsync"] = (s, t) => s.GetRequiredService<IPipelineService>().DeletePipelineAsync(t.EmptyPipeline.Id),
            ["IPipelineService.DeleteStageAsync"] = (s, t) => s.GetRequiredService<IPipelineService>().DeleteStageAsync(t.NextStage.Id),
            ["IAttachmentService.UploadAsync"] = (s, t) => s.GetRequiredService<IAttachmentService>().UploadAsync(Csv("new"), "new.txt", "text/plain", RelatedToType.Company, t.Company.Id),
            ["IAttachmentService.DeleteAsync"] = (s, t) => s.GetRequiredService<IAttachmentService>().DeleteAsync(t.Attachment.Id)
        };

        [Fact]
        public void Every_Service_Method_That_Is_Not_A_Read_Is_Covered()
        {
            var writes = typeof(ICompanyService).Assembly.GetTypes()
                .Where(t => t.IsInterface && t.Namespace == typeof(ICompanyService).Namespace)
                .SelectMany(t => t.GetMethods().Where(m => !Regex.IsMatch(m.Name, "^(Get|Search|OpenRead)")).Select(m => $"{t.Name}.{m.Name}"));

            Assert.Equal(writes.Order(), ServiceWrites.Keys.Order());
        }

        [Fact]
        public async Task Administrator_Can_Use_Every_Service_Write()
        {
            var email = await NewUserAsync("Admin");
            await using var circuit = await TestCircuit.OpenAsync(App, "alpha", email);

            Assert.Empty(await RefusedAsync(ServiceWrites, (write, target) => write(circuit.Services, target)));
        }

        public static TheoryData<string> WaysToLoseAccess => ["read-only from the start", "role removed", "membership removed", "password changed", "locked out", "signed out in another tab"];

        [Theory]
        [MemberData(nameof(WaysToLoseAccess))]
        public async Task Service_Writes_Are_Refused_In_An_Open_Circuit(string reason)
        {
            await using var circuit = await OpenAndLoseAccessAsync(reason);

            Assert.Empty(await AllowedAsync(ServiceWrites, (write, target) => write(circuit.Services, target)));
        }

        [Fact]
        public async Task Scope_Without_A_User_Cannot_Write()
        {
            await using var scope = App.Services.CreateAsyncScope();
            var tenant = data.Alpha.Tenant;
            scope.ServiceProvider.GetRequiredService<Crm.Application.Common.Multitenancy.ITenantContextAccessor>().Current = new(tenant.Id, tenant.Slug, tenant.Name);

            Assert.Empty(await AllowedAsync(ServiceWrites, (write, target) => write(scope.ServiceProvider, target)));
        }

        // ---- Component event handlers ----

        internal static readonly Dictionary<string, Func<TestCircuit, Target, Task>> ComponentWrites = new()
        {
            ["ActivityEditor: add"] = (c, t) => c.RaiseAsync<ActivityEditor>("SaveAsync", About(t), f => f["_notes"] = "Added"),
            ["ActivityEditor: edit"] = (c, t) => c.RaiseAsync<ActivityEditor>("SaveAsync", About(t), f => (f["_id"], f["_notes"]) = (t.Activity.Id, "Changed")),
            ["ActivityEditor: delete"] = (c, t) => c.RaiseAsync<ActivityEditor>("ConfirmDeleteAsync", About(t), f => f["_id"] = t.Activity.Id),
            ["ActivitiesList: delete"] = (c, t) => c.RaiseAsync<ActivitiesList>("ConfirmDeleteAsync", About(t), f => f["_pendingDeleteId"] = t.Activity.Id),
            ["CompanyDetails: save"] = (c, t) => c.RaiseAsync<CompanyDetails>("SaveAsync", Id(t.Company.Id), f => ((Company)f["_company"]!).Name = "Changed"),
            ["CompanyDetails: upload"] = (c, t) => c.RaiseAsync<CompanyDetails>("OnUpload", Id(t.Company.Id), null, Upload()),
            ["CompanyDetails: delete attachment"] = (c, t) => c.RaiseAsync<CompanyDetails>("ConfirmDeleteAttachmentAsync", Id(t.Company.Id), f => f["_pendingAttachmentId"] = t.Attachment.Id),
            ["CompanyDetails: delete"] = (c, t) => c.RaiseAsync<CompanyDetails>("DeleteAsync", Id(t.Company.Id)),
            ["ContactDetails: save"] = (c, t) => c.RaiseAsync<ContactDetails>("SaveAsync", Id(t.Contact.Id), f => ((Contact)f["_contact"]!).FirstName = "Changed"),
            ["ContactDetails: upload"] = (c, t) => c.RaiseAsync<ContactDetails>("OnUpload", Id(t.Contact.Id), null, Upload()),
            ["ContactDetails: delete attachment"] = (c, t) => c.RaiseAsync<ContactDetails>("ConfirmDeleteAttachmentAsync", Id(t.Contact.Id), f => f["_pendingAttachmentId"] = t.Attachment.Id),
            ["ContactDetails: delete"] = (c, t) => c.RaiseAsync<ContactDetails>("DeleteAsync", Id(t.Contact.Id)),
            ["DealDetails: save"] = (c, t) => c.RaiseAsync<DealDetails>("SaveAsync", Id(t.Deal.Id), f => ((Deal)f["_deal"]!).Title = "Changed"),
            ["DealDetails: upload"] = (c, t) => c.RaiseAsync<DealDetails>("OnUpload", Id(t.Deal.Id), null, Upload()),
            ["DealDetails: delete attachment"] = (c, t) => c.RaiseAsync<DealDetails>("ConfirmDeleteAttachmentAsync", Id(t.Deal.Id), f => f["_pendingAttachmentId"] = t.Attachment.Id),
            ["DealDetails: delete"] = (c, t) => c.RaiseAsync<DealDetails>("DeleteAsync", Id(t.Deal.Id)),
            ["Deals: quick edit"] = (c, t) => c.RaiseAsync<Deals>("SaveQuickEditAsync", null, f => f["_editDeal"] = t.ChangedDeal()),
            ["Deals: Kanban drop"] = (c, t) => c.RaiseAsync<Deals>("OnDropAsync", null, f => f["_draggingDealId"] = t.Deal.Id, t.NextStage.Id),
            ["Deals: mobile move"] = (c, t) => c.RaiseAsync<Deals>("MoveDealToStageMobileAsync", null, null, t.CopyOfDeal(), t.NextStage.Id),
            ["TaskDetails: save"] = (c, t) => c.RaiseAsync<TaskDetails>("SaveAsync", Id(t.Task.Id), f => ((TaskItem)f["_task"]!).Title = "Changed"),
            ["TaskDetails: delete"] = (c, t) => c.RaiseAsync<TaskDetails>("DeleteAsync", Id(t.Task.Id)),
            ["Tasks: status"] = (c, t) => c.RaiseAsync<Tasks>("ChangeStatus", null, null, t.CopyOfTask(), "Done"),
            ["Tasks: owner"] = (c, t) => c.RaiseAsync<Tasks>("ChangeOwner", null, null, t.CopyOfTask(), t.UserId.ToString()),
            ["QuickCreateModal: company"] = (c, _) => c.RaiseAsync<QuickCreateModal>("Create", null, f => f["Title"] = "Added"),
            ["QuickCreateModal: contact"] = (c, _) => c.RaiseAsync<QuickCreateModal>("Create", null, f => (f["Type"], f["FirstName"], f["LastName"]) = ("Contact", "Added", "x")),
            ["QuickCreateModal: deal"] = (c, t) => c.RaiseAsync<QuickCreateModal>("Create", null, f => (f["Type"], f["Title"], f["StageId"]) = ("Deal", "Added", t.Stage.Id)),
            ["MobileQuickAdd: activity"] = (c, _) => c.RaiseAsync<MobileQuickAdd>("SaveActivityAsync", null, f => Set(f["_activity"]!, "Notes", "Added")),
            ["MobileQuickAdd: note"] = (c, _) => c.RaiseAsync<MobileQuickAdd>("SaveNoteAsync", null, f => Set(f["_note"]!, "Notes", "Added")),
            ["MobileQuickAdd: task"] = (c, _) => c.RaiseAsync<MobileQuickAdd>("SaveTaskAsync", null, f => Set(f["_task"]!, "Title", "Added"))
        };

        /// <summary>These components show a refusal as a message instead of letting it reach the error boundary.</summary>
        internal static bool ShowsAMessage(string write) => write.StartsWith("QuickCreateModal", StringComparison.Ordinal) || write.StartsWith("MobileQuickAdd", StringComparison.Ordinal);

        [Fact]
        public async Task Administrator_Can_Use_Every_Component_Write()
        {
            var email = await NewUserAsync("Admin");
            await using var circuit = await TestCircuit.OpenAsync(App, "alpha", email);

            Assert.Empty(await RefusedAsync(ComponentWrites, (write, target) => write(circuit, target)));
            Assert.Empty(circuit.Js.Errors);
        }

        [Theory]
        [MemberData(nameof(WaysToLoseAccess))]
        public async Task Component_Writes_Are_Refused_In_An_Open_Circuit(string reason)
        {
            await using var circuit = await OpenAndLoseAccessAsync(reason);

            Assert.Empty(await AllowedAsync(ComponentWrites, (write, target) => write(circuit, target), ShowsAMessage));
            Assert.Equal(ComponentWrites.Keys.Count(ShowsAMessage), circuit.Js.Errors.Count);
        }

        // ---- API ----

        internal static readonly Dictionary<string, Func<HttpClient, Target, Task<HttpResponseMessage>>> ApiWrites = new()
        {
            ["POST /api/companies"] = (c, _) => c.PostAsJsonAsync("/api/companies", new { name = "Added" }),
            ["PUT /api/companies/{id:guid}"] = (c, t) => c.PutAsJsonAsync($"/api/companies/{t.Company.Id}", new { name = "Changed" }),
            ["DELETE /api/companies/{id:guid}"] = (c, t) => c.DeleteAsync($"/api/companies/{t.Company.Id}"),
            ["POST /api/contacts"] = (c, _) => c.PostAsJsonAsync("/api/contacts", new { firstName = "Added", lastName = "x" }),
            ["PUT /api/contacts/{id:guid}"] = (c, t) => c.PutAsJsonAsync($"/api/contacts/{t.Contact.Id}", new { firstName = "Changed", lastName = "x" }),
            ["DELETE /api/contacts/{id:guid}"] = (c, t) => c.DeleteAsync($"/api/contacts/{t.Contact.Id}"),
            ["POST /api/deals"] = (c, t) => c.PostAsJsonAsync("/api/deals", new { title = "Added", amount = 1, currency = "EUR", probability = 1, stageId = t.Stage.Id }),
            ["PUT /api/deals/{id:guid}"] = (c, t) => c.PutAsJsonAsync($"/api/deals/{t.Deal.Id}", new { title = "Changed", amount = 1, currency = "EUR", probability = 1, stageId = t.NextStage.Id }),
            ["DELETE /api/deals/{id:guid}"] = (c, t) => c.DeleteAsync($"/api/deals/{t.Deal.Id}"),
            ["POST /api/activities"] = (c, _) => c.PostAsJsonAsync("/api/activities", new { type = 0, relatedTo = 0, status = 0, notes = "Added" }),
            ["PUT /api/activities/{id:guid}"] = (c, t) => c.PutAsJsonAsync($"/api/activities/{t.Activity.Id}", new { type = 0, status = 0, notes = "Changed" }),
            ["DELETE /api/activities/{id:guid}"] = (c, t) => c.DeleteAsync($"/api/activities/{t.Activity.Id}"),
            ["POST /api/tasks"] = (c, _) => c.PostAsJsonAsync("/api/tasks", new { title = "Added", relatedTo = 0, priority = 0, status = 0 }),
            ["PUT /api/tasks/{id:guid}"] = (c, t) => c.PutAsJsonAsync($"/api/tasks/{t.Task.Id}", new { title = "Changed", relatedTo = 0, priority = 0, status = 0 }),
            ["DELETE /api/tasks/{id:guid}"] = (c, t) => c.DeleteAsync($"/api/tasks/{t.Task.Id}")
        };

        [Fact]
        public void Every_Api_Endpoint_That_Is_Not_A_Read_Is_Covered()
        {
            var writes = App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
                .Where(e => e.RoutePattern.RawText!.StartsWith("/api", StringComparison.Ordinal) && !e.RoutePattern.RawText.StartsWith("/api/auth/", StringComparison.Ordinal))
                .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["ANY"]).Select(m => $"{m} {e.RoutePattern.RawText}"))
                .Where(e => !e.StartsWith("GET ", StringComparison.Ordinal) && !e.StartsWith("ANY /api/health/", StringComparison.Ordinal));

            Assert.Equal(ApiWrites.Keys.Order(), writes.Order());
        }

        [Theory]
        [InlineData("administrator", HttpStatusCode.OK)]
        [InlineData("read-only from the start", HttpStatusCode.Forbidden)]
        [InlineData("role removed", HttpStatusCode.Forbidden)]
        [InlineData("membership removed", HttpStatusCode.Unauthorized)]
        [InlineData("password changed", HttpStatusCode.Unauthorized)]
        [InlineData("locked out", HttpStatusCode.Unauthorized)]
        public async Task Api_Writes_Follow_The_Current_Rights_Of_An_Issued_Token(string reason, HttpStatusCode expected)
        {
            var email = await NewUserAsync(reason.StartsWith("read-only", StringComparison.Ordinal) ? "User" : "Admin");
            var client = await App.WithTokenAsync("alpha", email);
            await LoseAccessAsync(email, reason, null);
            var wrong = new List<string>();

            foreach (var (name, write) in ApiWrites)
            {
                var target = await NewTargetAsync();
                var before = await SnapshotAsync();
                var response = await write(client, target);
                var changed = before != await SnapshotAsync();
                if (response.StatusCode != expected || changed != (expected == HttpStatusCode.OK))
                {
                    wrong.Add($"{name}: {(int)response.StatusCode}{(changed ? ", data changed" : string.Empty)}");
                }
            }

            Assert.Empty(wrong);
        }

        // ---- The public demo ----

        /// <summary>Not even a role that the visitor's account got by mistake opens the demo for changes.</summary>
        [Theory]
        [InlineData(null)]
        [InlineData("Admin")]
        public async Task Demo_Visitor_Cannot_Use_Any_Write(string? extraRole)
        {
            async Task ChangeRolesAsync(Func<Microsoft.AspNetCore.Identity.UserManager<Microsoft.AspNetCore.Identity.IdentityUser>, Microsoft.AspNetCore.Identity.IdentityUser, Task> change)
            {
                if (extraRole is not null)
                {
                    await App.WithUsersAsync("visitor@demo.example", change);
                }
            }

            await ChangeRolesAsync((users, user) => users.AddToRoleAsync(user, extraRole!));
            try
            {
                await using var circuit = await TestCircuit.OpenDemoAsync(App);

                Assert.Empty(await AllowedAsync(ServiceWrites, (write, target) => write(circuit.Services, target), tenant: DemoTenant.Id));
                Assert.Empty(await AllowedAsync(ComponentWrites, (write, target) => write(circuit, target), ShowsAMessage, DemoTenant.Id));
                Assert.Equal(ComponentWrites.Keys.Count(ShowsAMessage), circuit.Js.Errors.Count);
                foreach (var (name, write) in ApiWrites)
                {
                    var target = await NewTargetAsync(DemoTenant.Id);
                    var before = await SnapshotAsync();
                    var response = await write(circuit.Client, target);
                    Assert.True(response.StatusCode == HttpStatusCode.Forbidden && before == await SnapshotAsync(), $"{name}: {(int)response.StatusCode}");
                }
            }
            finally
            {
                await ChangeRolesAsync((users, user) => users.RemoveFromRoleAsync(user, extraRole!));
                await PublicDemo.RefreshAsync(App.Services, DateTime.UtcNow);
            }
        }

        // ---- Uploads ----

        [Theory]
        [InlineData("text/plain", 10, null)]
        [InlineData("text/html", 10, "content type")]
        [InlineData("text/plain", 11 * 1024 * 1024, "size")]
        public async Task Upload_From_A_Page_Follows_The_Storage_Rules(string contentType, int size, string? error)
        {
            await using var circuit = await TestCircuit.OpenAsync(App, "alpha", await NewUserAsync("Admin"));
            var target = await NewTargetAsync();
            var before = await SnapshotAsync();

            await circuit.RaiseAsync<CompanyDetails>("OnUpload", Id(target.Company.Id), null, Upload(contentType, size));

            if (error is null)
            {
                Assert.Empty(circuit.Js.Errors);
                var stored = await App.WithDbAsync(db => db.Attachments.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.RelatedId == target.Company.Id && a.FileName == "upload.txt"));
                Assert.Equal((size, data.Alpha.Tenant.Id), ((int)stored.Size, stored.TenantId));
            }
            else
            {
                Assert.Contains(error, Assert.Single(circuit.Js.Errors), StringComparison.OrdinalIgnoreCase);
                Assert.Equal(before, await SnapshotAsync());
            }
        }

        [Fact]
        public async Task Upload_To_A_Record_Of_Another_Tenant_Leaves_No_File()
        {
            await using var circuit = await TestCircuit.OpenAsync(App, "alpha", await NewUserAsync("Admin"));
            var before = await SnapshotAsync();

            await Assert.ThrowsAsync<Crm.Application.Common.Multitenancy.TenantIsolationException>(() => circuit.Services.GetRequiredService<IAttachmentService>()
                .UploadAsync(Csv("x"), "x.txt", "text/plain", RelatedToType.Company, data.Beta.Company.Id));

            Assert.Equal(before, await SnapshotAsync());
        }

        [Theory]
        [InlineData(RelatedToType.Company)]
        [InlineData(RelatedToType.Contact)]
        [InlineData(RelatedToType.Deal)]
        public async Task Deleting_A_Record_Deletes_All_Its_Files_And_No_Others(RelatedToType type)
        {
            await using var circuit = await TestCircuit.OpenAsync(App, "alpha", await NewUserAsync("Admin"));
            var files = circuit.Services.GetRequiredService<IAttachmentService>();
            var (target, other) = (await NewTargetAsync(), await NewTargetAsync());
            Guid Of(Target t) => type switch { RelatedToType.Company => t.Company.Id, RelatedToType.Contact => t.Contact.Id, _ => t.Deal.Id };
            var kept = await files.UploadAsync(Csv("kept"), "kept.txt", "text/plain", type, Of(other));
            var gone = new[] { await files.UploadAsync(Csv("1"), "1.txt", "text/plain", type, Of(target)), await files.UploadAsync(Csv("2"), "2.txt", "text/plain", type, Of(target)) };

            await (type switch
            {
                RelatedToType.Company => circuit.RaiseAsync<CompanyDetails>("DeleteAsync", Id(Of(target))),
                RelatedToType.Contact => circuit.RaiseAsync<ContactDetails>("DeleteAsync", Id(Of(target))),
                _ => circuit.RaiseAsync<DealDetails>("DeleteAsync", Id(Of(target)))
            });

            Assert.Empty(await files.GetForAsync(type, Of(target)));
            var storage = App.Services.GetRequiredService<IFileStorage>();
            foreach (var file in gone)
            {
                await Assert.ThrowsAnyAsync<Exception>(() => storage.OpenReadAsync(file.BlobRef!, default));
            }

            await using var content = await files.OpenReadAsync(kept.Id);
            Assert.Equal(4, content.Length);
        }

        // ---- Helpers ----

        private async Task<string> NewUserAsync(string role)
        {
            var email = $"eve-{Guid.NewGuid():N}@alpha.test";
            await App.AddUserAsync(email, role, data.Alpha.Tenant);
            return email;
        }

        private async Task<TestCircuit> OpenAndLoseAccessAsync(string reason)
        {
            var email = await NewUserAsync(reason.StartsWith("read-only", StringComparison.Ordinal) ? "User" : "Admin");
            var circuit = await TestCircuit.OpenAsync(App, "alpha", email);
            await LoseAccessAsync(email, reason, circuit);
            return circuit;
        }

        private async Task LoseAccessAsync(string email, string reason, TestCircuit? circuit)
        {
            if (reason == "signed out in another tab")
            {
                await PostgresApp.SignOutAsync(circuit!.Client);
                return;
            }

            await App.WithUsersAsync(email, async (users, user) => Assert.True((reason switch
            {
                "role removed" => await users.RemoveFromRoleAsync(user, "Admin"),
                "membership removed" => await users.RemoveClaimAsync(user, new System.Security.Claims.Claim("tenant", data.Alpha.Tenant.Id.ToString())),
                "password changed" => await users.ChangePasswordAsync(user, PostgresApp.AdminPassword, "Another-Synthetic-1!"),
                "locked out" => await users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddHours(1)),
                _ => Microsoft.AspNetCore.Identity.IdentityResult.Success
            }).Succeeded));
        }

        /// <summary>Runs every write on fresh records and returns those that were not refused cleanly.</summary>
        private async Task<List<string>> AllowedAsync<T>(Dictionary<string, T> writes, Func<T, Target, Task> run, Func<string, bool>? isHandled = null, Guid? tenant = null)
        {
            var allowed = new List<string>();
            foreach (var (name, write) in writes)
            {
                var target = await NewTargetAsync(tenant);
                var before = await SnapshotAsync();
                var error = await Record.ExceptionAsync(() => run(write, target));
                if (before != await SnapshotAsync())
                {
                    allowed.Add($"{name}: data changed");
                }
                else if (error is not PermissionDeniedException && isHandled?.Invoke(name) != true)
                {
                    allowed.Add($"{name}: {error?.GetType().Name ?? "no error"}");
                }
            }

            return allowed;
        }

        private async Task<List<string>> RefusedAsync<T>(Dictionary<string, T> writes, Func<T, Target, Task> run)
        {
            var refused = new List<string>();
            foreach (var (name, write) in writes)
            {
                var target = await NewTargetAsync();
                var before = await SnapshotAsync();
                var error = await Record.ExceptionAsync(() => run(write, target));
                if (error is not null || before == await SnapshotAsync())
                {
                    refused.Add($"{name}: {error?.Message ?? "nothing changed"}");
                }
            }

            return refused;
        }

        private Task<Target> NewTargetAsync(Guid? tenantId = null) => NewTargetAsync(App, tenantId ?? data.Alpha.Tenant.Id, "alpha", data.Alpha.AdminId);

        internal static Task<Target> NewTargetAsync(PostgresApp app, Guid tenant, string folder, Guid userId) => app.WithDbAsync(async db =>
        {
            var pipeline = new Pipeline { Id = Guid.NewGuid(), TenantId = tenant, Name = "Target" };
            var stage = new Stage { Id = Guid.NewGuid(), TenantId = tenant, Name = "First", Order = 1, PipelineId = pipeline.Id };
            var company = new Company { Id = Guid.NewGuid(), TenantId = tenant, Name = "Target" };
            var path = await app.Services.GetRequiredService<IFileStorage>().SaveAsync(Csv("target"), "target.txt", "text/plain", tenant, folder, default);
            var target = new Target(
                company,
                new Contact { Id = Guid.NewGuid(), TenantId = tenant, FirstName = "Target", LastName = "x" },
                pipeline,
                new Pipeline { Id = Guid.NewGuid(), TenantId = tenant, Name = "Empty" },
                stage,
                new Stage { Id = Guid.NewGuid(), TenantId = tenant, Name = "Second", Order = 2, PipelineId = pipeline.Id },
                new Deal { Id = Guid.NewGuid(), TenantId = tenant, Title = "Target", Currency = "EUR", StageId = stage.Id },
                new Activity { Id = Guid.NewGuid(), TenantId = tenant, Notes = "Target" },
                new TaskItem { Id = Guid.NewGuid(), TenantId = tenant, Title = "Target" },
                new Attachment { Id = Guid.NewGuid(), TenantId = tenant, FileName = "target.txt", ContentType = "text/plain", BlobRef = path, RelatedTo = RelatedToType.Company, RelatedId = company.Id },
                userId);
            db.AddRange(target.Company, target.Contact, target.Pipeline, target.EmptyPipeline, target.Stage, target.NextStage, target.Deal, target.Activity, target.Task, target.Attachment);
            await db.SaveChangesAsync();
            return target;
        });

        private Task<string> SnapshotAsync() => SnapshotAsync(App, "*");

        /// <summary>All tenant data and stored files, as text; or those of one tenant.</summary>
        internal static Task<string> SnapshotAsync(PostgresApp app, string folder, Guid? tenant = null) => app.WithDbAsync(async db =>
        {
            async Task<string> Rows<T>(IQueryable<T> rows)
                where T : class, Crm.Domain.Common.ITenantOwned
                => string.Join('\n', (await rows.IgnoreQueryFilters().AsNoTracking().Where(r => tenant == null || r.TenantId == tenant).ToListAsync()).Select(r => JsonSerializer.Serialize(r)).Order(StringComparer.Ordinal));

            var root = app.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["Attachments:UploadsRootPath"]!;
            return string.Join('\n',
                await Rows(db.Companies), await Rows(db.Contacts), await Rows(db.Pipelines), await Rows(db.Stages), await Rows(db.Deals),
                await Rows(db.Activities), await Rows(db.Tasks), await Rows(db.Attachments),
                string.Join('\n', Directory.EnumerateDirectories(root, folder).SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories)).Order(StringComparer.Ordinal)));
        });

        private static MemoryStream Csv(string text) => new(Encoding.UTF8.GetBytes(text));

        internal static Dictionary<string, object?> Id(Guid id) => new() { ["Id"] = id };

        private static Dictionary<string, object?> About(Target t) => new() { ["RelatedTo"] = RelatedToType.Company, ["RelatedId"] = t.Company.Id };

        private static void Set(object form, string property, object value) => form.GetType().GetProperty(property)!.SetValue(form, value);

        internal static InputFileChangeEventArgs Upload(string contentType = "text/plain", int size = 10) => new([new BrowserFile(contentType, size)]);

        private sealed class BrowserFile(string contentType, int size) : IBrowserFile
        {
            public string Name => "upload.txt";
            public DateTimeOffset LastModified => DateTimeOffset.UnixEpoch;
            public long Size => size;
            public string ContentType => contentType;
            public Stream OpenReadStream(long maxAllowedSize = 512000, CancellationToken cancellationToken = default) => new MemoryStream(new byte[size]);
        }

        internal sealed record Target(
            Company Company, Contact Contact, Pipeline Pipeline, Pipeline EmptyPipeline, Stage Stage, Stage NextStage,
            Deal Deal, Activity Activity, TaskItem Task, Attachment Attachment, Guid UserId)
        {
            public Deal CopyOfDeal() => new() { Id = Deal.Id, TenantId = Deal.TenantId, Title = Deal.Title, Currency = Deal.Currency, StageId = Deal.StageId };

            public Deal ChangedDeal()
            {
                var deal = CopyOfDeal();
                deal.Title = "Changed";
                return deal;
            }

            public TaskItem CopyOfTask() => new() { Id = Task.Id, TenantId = Task.TenantId, Title = Task.Title };
        }
    }
}

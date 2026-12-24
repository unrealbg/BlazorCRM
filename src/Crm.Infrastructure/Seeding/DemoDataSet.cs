namespace Crm.Infrastructure.Seeding
{
    using System.Security.Cryptography;
    using System.Text;
    using Crm.Domain.Entities;
    using Crm.Domain.Enums;
    using TaskStatus = Crm.Domain.Enums.TaskStatus;

    /// <summary>
    /// The sample CRM. Every person and company is invented: addresses do not exist, email domains end in the
    /// reserved ".example", and phone numbers are from the 555-01xx range that is reserved for fiction.
    /// The same tenant and day always give the same records; dates are relative to that day, so the
    /// dashboard has something to show at any time.
    /// </summary>
    internal static class DemoDataSet
    {
        private static readonly string[] StageNames = ["New", "Qualified", "Proposal", "Won", "Lost"];

        private static readonly (string Name, string Domain, string Industry, string Address, string Tags)[] Companies =
        [
            ("Brindlewick Freight", "brindlewick.example", "Logistics", "14 Example Street, Sampleton", "key account"),
            ("Quillmere Press", "quillmere.example", "Publishing", "3 Placeholder Lane, Mockford", "partner"),
            ("Tarnwick Robotics", "tarnwick.example", "Manufacturing", "88 Specimen Road, Testbury", "key account"),
            ("Oakhollow Dental Group", "oakhollow.example", "Healthcare", "21 Illustration Avenue, Sampleton", ""),
            ("Vellumbay Architects", "vellumbay.example", "Architecture", "7 Draft Square, Mockford", "partner"),
            ("Pinemarsh Energy", "pinemarsh.example", "Energy", "150 Imaginary Way, Fictown", "key account"),
            ("Solwick Textiles", "solwick.example", "Manufacturing", "42 Pretend Row, Testbury", ""),
            ("Marrowfield Foods", "marrowfield.example", "Food and beverage", "9 Example Market, Fictown", "newsletter"),
            ("Lanternhill Academy", "lanternhill.example", "Education", "60 Sample Campus, Mockford", ""),
            ("Coppergate Studio", "coppergate.example", "Design", "5 Mockup Mews, Sampleton", "newsletter"),
            ("Harborlight Clinics", "harborlight.example", "Healthcare", "31 Notional Quay, Fictown", ""),
            ("Fennimore Outfitters", "fennimore.example", "Retail", "18 Invented Parade, Testbury", "newsletter"),
            ("Wrenfold Software", "wrenfold.example", "Software", "2 Virtual Court, Mockford", "partner"),
            ("Juniper & Slate", "juniperslate.example", "Retail", "77 Example Arcade, Sampleton", "prospect")
        ];

        private static readonly (string First, string Last, int Company, string Position, string Tags)[] Contacts =
        [
            ("Avery", "Lindqvist", 0, "Operations director", "decision maker"),
            ("Tomas", "Hale", 0, "Fleet manager", ""),
            ("Priya", "Marlowe", 1, "Managing editor", "decision maker"),
            ("Jonas", "Weatherby", 1, "Production lead", ""),
            ("Selene", "Okafor", 2, "Head of engineering", "decision maker"),
            ("Marek", "Dunmore", 2, "Plant manager", "technical"),
            ("Hana", "Bellweather", 2, "Procurement", ""),
            ("Luis", "Ferngrove", 3, "Practice owner", "decision maker"),
            ("Greta", "Ashdown", 3, "Office manager", ""),
            ("Noor", "Castellan", 4, "Partner", "decision maker"),
            ("Emil", "Rookwood", 4, "Project architect", "technical"),
            ("Dalia", "Stormont", 5, "Chief operating officer", "decision maker"),
            ("Viktor", "Penhallow", 5, "Grid analyst", "technical"),
            ("Imani", "Thornbury", 6, "Founder", "decision maker"),
            ("Oskar", "Fairweather", 6, "Buyer", ""),
            ("Leila", "Brackenridge", 7, "Supply chain lead", "decision maker"),
            ("Mateo", "Winslade", 8, "Head teacher", "decision maker"),
            ("Freya", "Ollerton", 8, "IT coordinator", "technical"),
            ("Kenji", "Harcastle", 9, "Creative director", "decision maker"),
            ("Amara", "Sedgewick", 10, "Clinic director", "decision maker"),
            ("Piotr", "Langmere", 10, "Systems administrator", "technical"),
            ("Celeste", "Drummond", 11, "Head of e-commerce", "decision maker"),
            ("Rafael", "Stonebridge", 12, "Chief technology officer", "technical"),
            ("Ingrid", "Maplewood", 12, "Partnerships", ""),
            ("Zoe", "Calloway", 13, "Owner", "decision maker")
        ];

        // Open deals: stage 0 to 2, closing in some days.
        private static readonly (string Title, int Contact, decimal Amount, int Stage, int Probability, int Owner, int ClosesInDays)[] OpenDeals =
        [
            ("Route planning rollout", 0, 48_000, 2, 70, 0, 12),
            ("Driver onboarding portal", 1, 12_500, 1, 40, 1, 34),
            ("Digital archive", 2, 21_000, 0, 15, 2, 62),
            ("Assembly line dashboard", 4, 86_000, 2, 65, 0, 19),
            ("Spare parts catalogue", 6, 17_400, 1, 35, 1, 41),
            ("Patient reminders", 7, 9_800, 2, 75, 2, 8),
            ("Studio project tracker", 9, 26_300, 1, 45, 0, 27),
            ("Metering data platform", 11, 124_000, 1, 40, 1, 75),
            ("Outage reporting", 12, 38_600, 0, 20, 0, 58),
            ("Wholesale order desk", 13, 15_900, 0, 10, 2, 49),
            ("Cold chain monitoring", 15, 54_200, 2, 60, 1, 23),
            ("Parent communication hub", 16, 11_700, 1, 50, 2, 30),
            ("Device inventory", 17, 6_400, 0, 20, 2, 66),
            ("Brand asset library", 18, 13_200, 1, 45, 0, 37),
            ("Appointment self-service", 19, 42_500, 0, 25, 1, 54),
            ("Storefront refresh", 21, 19_800, 2, 80, 2, 5),
            ("Partner integration kit", 22, 31_000, 1, 55, 0, 44)
        ];

        // Closed deals: months ago and day of that month.
        private static readonly (string Title, int Contact, decimal Amount, bool Won, int Owner, int MonthsAgo, int Day)[] ClosedDeals =
        [
            ("Warehouse labels", 0, 18_200, true, 0, 0, 3),
            ("Inspection checklists", 5, 27_500, true, 1, 0, 8),
            ("Newsletter migration", 3, 7_900, false, 2, 0, 6),
            ("Maintenance contract", 4, 36_400, true, 0, 1, 11),
            ("Menu planning tool", 15, 9_600, true, 2, 1, 22),
            ("Site survey app", 10, 14_800, false, 1, 1, 17),
            ("Tenant energy reports", 11, 41_000, true, 1, 2, 9),
            ("Loyalty programme", 21, 22_300, false, 2, 2, 24),
            ("Reading room booking", 16, 8_700, true, 2, 3, 13),
            ("Support retainer", 22, 24_000, true, 0, 3, 27),
            ("Fabric sample tracker", 14, 11_200, true, 1, 4, 5),
            ("Referral letters", 20, 16_900, true, 0, 5, 19),
            ("Print scheduling", 3, 13_400, true, 2, 6, 8),
            ("Yard cameras", 1, 33_800, true, 0, 6, 21),
            ("Clinic intranet", 19, 28_100, false, 1, 7, 14),
            ("Tooling audit", 5, 19_700, true, 1, 7, 26),
            ("Exhibition microsite", 18, 10_500, true, 2, 8, 12),
            ("Load forecasting pilot", 12, 29_900, true, 0, 9, 7),
            ("Timetable importer", 17, 12_600, true, 1, 10, 20),
            ("Drawing register", 9, 15_300, true, 2, 11, 16)
        ];

        // Related record: "c" company, "p" person, "d" open deal. Offset in hours from 09:00 of the day.
        private static readonly (ActivityType Type, string Notes, char Related, int Index, int Owner, int Hours, ActivityStatus Status)[] Activities =
        [
            (ActivityType.Meeting, "Walk through the rollout plan and agree on the pilot depot", 'd', 0, 0, 2, ActivityStatus.Pending),
            (ActivityType.Call, "Confirm the revised quote with procurement", 'd', 3, 0, 5, ActivityStatus.Pending),
            (ActivityType.Email, "Send the reminder templates for approval", 'd', 5, 2, 24, ActivityStatus.Pending),
            (ActivityType.Meeting, "Demo of the storefront prototype", 'd', 15, 2, 29, ActivityStatus.Pending),
            (ActivityType.Call, "Ask about the integration deadline", 'd', 16, 0, 50, ActivityStatus.Pending),
            (ActivityType.Meeting, "Quarterly review", 'c', 5, 1, 76, ActivityStatus.Pending),
            (ActivityType.Email, "Share the data protection questionnaire", 'c', 10, 1, 98, ActivityStatus.Pending),
            (ActivityType.Call, "Introduction call after the trade fair", 'p', 24, 2, 122, ActivityStatus.Pending),
            (ActivityType.Call, "Discussed fleet size and depot opening hours", 'd', 0, 0, -22, ActivityStatus.Completed),
            (ActivityType.Email, "Sent the updated proposal", 'd', 3, 0, -26, ActivityStatus.Completed),
            (ActivityType.Note, "Prefers short written summaries over calls", 'p', 4, 0, -48, ActivityStatus.Completed),
            (ActivityType.Meeting, "On-site visit, collected line speed data", 'c', 2, 1, -70, ActivityStatus.Completed),
            (ActivityType.Call, "Budget approved for the next quarter", 'd', 10, 1, -94, ActivityStatus.Completed),
            (ActivityType.Email, "Shared two reference projects", 'd', 6, 0, -120, ActivityStatus.Completed),
            (ActivityType.Note, "Decision goes through the operations board", 'c', 0, 0, -145, ActivityStatus.Completed),
            (ActivityType.Meeting, "Requirements workshop with the grid team", 'd', 7, 1, -168, ActivityStatus.Completed),
            (ActivityType.Call, "Rescheduled by the customer", 'd', 11, 2, -190, ActivityStatus.Canceled),
            (ActivityType.Email, "Answered questions about data export", 'p', 22, 0, -214, ActivityStatus.Completed),
            (ActivityType.Meeting, "Kick-off for the brand library", 'd', 13, 0, -240, ActivityStatus.Completed),
            (ActivityType.Note, "Interested in a yearly plan", 'c', 11, 2, -290, ActivityStatus.Completed)
        ];

        private static readonly (string Title, char Related, int Index, int Owner, int Hours, TaskPriority Priority, TaskStatus Status)[] Tasks =
        [
            ("Prepare the pilot agreement", 'd', 0, 0, 7, TaskPriority.Urgent, TaskStatus.InProgress),
            ("Update the quote with the new volumes", 'd', 3, 0, 8, TaskPriority.High, TaskStatus.Todo),
            ("Collect feedback on the reminder texts", 'd', 5, 2, -17, TaskPriority.High, TaskStatus.InProgress),
            ("Follow up on the unsigned order form", 'd', 15, 2, -41, TaskPriority.Urgent, TaskStatus.Todo),
            ("Book a room for the prototype demo", 'd', 15, 2, 26, TaskPriority.Medium, TaskStatus.Todo),
            ("Draft the integration checklist", 'd', 16, 0, 52, TaskPriority.Medium, TaskStatus.InProgress),
            ("Estimate sensor installation", 'd', 10, 1, 74, TaskPriority.High, TaskStatus.Todo),
            ("Prepare slides for the quarterly review", 'c', 5, 1, 75, TaskPriority.Medium, TaskStatus.Todo),
            ("Check references for the clinic group", 'c', 10, 1, 100, TaskPriority.Low, TaskStatus.Todo),
            ("Clean up duplicate tags", ' ', 0, 1, 124, TaskPriority.Low, TaskStatus.Todo),
            ("Send the welcome pack", 'p', 24, 2, 148, TaskPriority.Medium, TaskStatus.Todo),
            ("Plan the spring newsletter", ' ', 0, 2, 220, TaskPriority.Low, TaskStatus.Todo),
            ("Record the outcome of the site visit", 'c', 2, 1, -66, TaskPriority.Medium, TaskStatus.Done),
            ("Send the revised proposal", 'd', 3, 0, -27, TaskPriority.High, TaskStatus.Done),
            ("Verify the billing address", 'c', 7, 2, -98, TaskPriority.Low, TaskStatus.Done),
            ("Compare hosting options", 'd', 7, 1, -140, TaskPriority.Medium, TaskStatus.Canceled)
        ];

        /// <summary>Records in the order in which they refer to each other.</summary>
        public static List<BaseEntity> Create(Guid tenantId, DateTime todayUtc, IReadOnlyList<Guid> owners)
        {
            var today = DateTime.SpecifyKind(todayUtc.Date, DateTimeKind.Utc);
            var month = new DateTime(today.Year, today.Month, 1, 0, 0, 0, DateTimeKind.Utc);
            var created = today.AddMonths(-12);
            Guid Id(string key) => CreateId(tenantId, key);
            Guid? Owner(int index) => owners.Count == 0 ? null : owners[index % owners.Count];
            (RelatedToType, Guid?) Related(char kind, int index) => kind switch
            {
                'c' => (RelatedToType.Company, Id($"company:{index}")),
                'p' => (RelatedToType.Contact, Id($"contact:{index}")),
                'd' => (RelatedToType.Deal, Id($"open:{index}")),
                _ => (RelatedToType.None, null)
            };

            var pipeline = new Pipeline { Id = Id("pipeline"), TenantId = tenantId, Name = "Sales" };
            var records = new List<BaseEntity> { pipeline };
            records.AddRange(StageNames.Select((name, i) => new Stage { Id = Id($"stage:{i}"), TenantId = tenantId, PipelineId = pipeline.Id, Name = name, Order = i + 1 }));
            records.AddRange(Companies.Select((c, i) => new Company
            {
                Id = Id($"company:{i}"),
                TenantId = tenantId,
                Name = c.Name,
                Industry = c.Industry,
                Address = c.Address,
                Tags = Split(c.Tags),
                CreatedAtUtc = created.AddDays(i)
            }));
            records.AddRange(Contacts.Select((c, i) => new Contact
            {
                Id = Id($"contact:{i}"),
                TenantId = tenantId,
                FirstName = c.First,
                LastName = c.Last,
                Email = $"{c.First}.{c.Last}@{Companies[c.Company].Domain}".ToLowerInvariant(),
                Phone = $"+1 202-555-{100 + i:0000}",
                Position = c.Position,
                CompanyId = Id($"company:{c.Company}"),
                Tags = Split(c.Tags),
                CreatedAtUtc = created.AddDays(i)
            }));

            Deal NewDeal(string key, string title, int contact, decimal amount, int stage, int probability, int owner, DateTime close, DealStatus status) => new()
            {
                Id = Id(key),
                TenantId = tenantId,
                Title = title,
                Amount = amount,
                Currency = "USD",
                Probability = probability,
                StageId = Id($"stage:{stage}"),
                OwnerId = Owner(owner),
                ContactId = Id($"contact:{contact}"),
                CompanyId = Id($"company:{Contacts[contact].Company}"),
                CloseDate = close,
                Status = status,
                CreatedAtUtc = created
            };
            records.AddRange(OpenDeals.Select((d, i) => NewDeal($"open:{i}", d.Title, d.Contact, d.Amount, d.Stage, d.Probability, d.Owner, today.AddDays(d.ClosesInDays), DealStatus.Open)));
            records.AddRange(ClosedDeals.Select((d, i) => NewDeal(
                $"closed:{i}", d.Title, d.Contact, d.Amount, d.Won ? 3 : 4, d.Won ? 100 : 0, d.Owner,
                // Early in the month the deals of this month must not lie in the future.
                month.AddMonths(-d.MonthsAgo).AddDays((d.MonthsAgo == 0 ? Math.Min(d.Day, today.Day) : d.Day) - 1),
                d.Won ? DealStatus.Won : DealStatus.Lost)));

            records.AddRange(Activities.Select((a, i) =>
            {
                var (relatedTo, relatedId) = Related(a.Related, a.Index);
                return new Activity
                {
                    Id = Id($"activity:{i}"),
                    TenantId = tenantId,
                    Type = a.Type,
                    Notes = a.Notes,
                    RelatedTo = relatedTo,
                    RelatedId = relatedId,
                    OwnerId = Owner(a.Owner),
                    DueAt = today.AddHours(9 + a.Hours),
                    Status = a.Status,
                    CreatedAtUtc = created
                };
            }));
            records.AddRange(Tasks.Select((t, i) =>
            {
                var (relatedTo, relatedId) = Related(t.Related, t.Index);
                return new TaskItem
                {
                    Id = Id($"task:{i}"),
                    TenantId = tenantId,
                    Title = t.Title,
                    RelatedTo = relatedTo,
                    RelatedId = relatedId,
                    OwnerId = Owner(t.Owner),
                    DueAt = today.AddHours(9 + t.Hours),
                    Priority = t.Priority,
                    Status = t.Status,
                    CreatedAtUtc = created
                };
            }));
            return records;
        }

        /// <summary>The same key gives the same identifier within a tenant and another one in every other tenant.</summary>
        public static Guid CreateId(Guid tenantId, string key)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{tenantId:N}/{key}"));
            return new Guid(hash.AsSpan(0, 16));
        }

        private static List<string> Split(string tags) => tags.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
    }
}

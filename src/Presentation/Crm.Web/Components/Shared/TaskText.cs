namespace Crm.Web.Components.Shared
{
    using TaskStatus = Crm.Domain.Enums.TaskStatus;

    public static class TaskText
    {
        public static string Status(TaskStatus status) => status switch
        {
            TaskStatus.Todo => "To do",
            TaskStatus.InProgress => "In progress",
            _ => status.ToString()
        };
    }
}

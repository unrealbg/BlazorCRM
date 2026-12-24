# Mobile Notifications Feature

## Overview

Full-screen mobile notifications panel with real-time updates and mark-as-read. A notification is always addressed to one
user or to one tenant; there is no broadcast to everyone.

## Components

### NotificationsPanel.razor

- **Mobile**: Full-screen panel with bottom sheet behavior
- **Desktop**: Centered modal (480px max-width, 70vh max-height)
- **Features**:
  - Real-time notification updates
  - Mark individual notifications as read
  - Severity chips (Info, Success, Warning, Error)
  - Relative timestamps (e.g., "5m ago", "2h ago")
  - Empty state with icon
  - Unread count badge in header

### HeaderBar.razor

- Bell icon with unread count badge
- Opens NotificationsPanel on click
- Badge hidden when count is 0
- Updates when a notification arrives or is read

### NotificationsService.cs

- Scoped to a Blazor circuit; reads the user and tenant of that circuit
- Subscribes to `INotificationService` in process, because the components already run on the server

### INotificationService / InMemoryNotificationService

- **PublishAsync(tenantId, userId, ...)**: store and push to one user, or to the whole tenant when `userId` is null
- **GetRecentAsync / GetUnreadCountAsync / MarkAsReadAsync**: always for a `NotificationAudience` (tenant and user); the read state is kept per user
- **Subscribe**: in-process updates for one audience
- In-memory storage (max 100 items per tenant), lost on restart

## Styling

### Mobile (< 768px)

- Full-screen overlay with backdrop blur
- Bottom sheet slides up
- Rounded top corners (24px)
- Touch-optimized spacing

### Desktop (>= 768px)

- Centered modal
- Rounded corners (24px)
- Max width: 480px
- Max height: 70vh

### Severity Colors

- **Info**: Blue (`#2563eb`)
- **Success**: Green (`#059669`)
- **Warning**: Orange (`#d97706`)
- **Error**: Red (`#dc2626`)
- Dark mode variants included

## Usage

### Sending Notifications (Server-side)

```csharp
// To one user
await notifications.PublishAsync(tenantId, userId, "Deal", "Deal won!", "Success");

// To everyone in the tenant
await notifications.PublishAsync(tenantId, null, "Deal", "Deal won!", "Success");
```

### Testing Notifications (Development)

```bash
# Development only. Needs an administrator token and notifies the tenant of that token.
curl -X POST "https://localhost:7125/api/dev/notify?message=Test&severity=Info" -H "Authorization: Bearer <accessToken>"
```

## API

### SignalR Hub

- **Endpoint**: `/hubs/notifications`
- **Authentication**: cookie or bearer token of the tenant of the host. Anonymous connections are rejected.
- **Groups**: assigned by the server from the validated claims (tenant, and user within the tenant)
- **Method**: `notify({ title, body, severity })`

### Dev Endpoint (Development only)

- **POST** `/api/dev/notify?message=string&severity=string`
- **Returns**: `{ message: "Notification sent" }`
- Requires the Admin role and notifies only the caller's tenant

## Future Enhancements

- Persistent storage (Database)
- Push notifications for mobile apps
- Notification preferences/settings
- Bulk mark-all-as-read
- Notification categories/filters

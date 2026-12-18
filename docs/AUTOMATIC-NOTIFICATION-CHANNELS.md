# Automatic notification channels

The settings page renders the channels provided by `AutomaticNotificationChannelCatalog`, one shared Arabic template per event and a separate switch for each eligible channel. The student inbox is one stored feed shown on web and in the app. Phone alerts are Firebase pushes to registered devices. WhatsApp uses the shared body without a separate title.

## Add a student channel

1. Implement `IAutomaticNotificationSender`. Its `Definition` provides a stable key (up to 20 characters), Arabic label, Bootstrap icon, and whether the channel uses a subject. Its `SupportsEvent` method can restrict the events it handles.
2. Register the implementation in dependency injection as an `IAutomaticNotificationSender`. The channel appears automatically on eligible events; no Razor change is needed. New channels are off by default. Do not register a placeholder as a working provider.
3. Implement provider readiness, recipient verification (`CanSendTo`), actual delivery, and provider-specific retries, deduplication, and logging in the sender. For example, an email sender must check the email field and the email verification timestamp, not rely on a verified phone. The dispatcher applies the central switch, overall student contact verification and the student's channel preference before calling it. Additional senders apply to student events only. They do not replay messages held before contact verification or handle guest submissions.
4. Verify isolation with a test sender before connecting a real provider. Do not store provider credentials in notification templates or routing rules.

## Existing templates

Nothing is removed. For a managed event without an explicit shared row, the first active Arabic legacy override is inherited in this order: WhatsApp, student inbox, then push. This prefers the old primary dispatch path. Editing creates or updates the shared `AllChannels` row. Reset marks that row inactive to restore the built-in text without deleting legacy copies or exposing an older override again. Native channels may add or strip operational content, such as the portal sign-in line, as before.

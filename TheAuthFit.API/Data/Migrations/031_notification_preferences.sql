-- Adds a per-user opt-out for abandoned-cart reminder emails, used by the new "Notification
-- preferences" panel on My profile (see ProfileController.GetPreferences/UpdatePreferences)
-- and checked by AbandonedCartReminderService before it emails a user about a cart they left
-- behind. Defaults to false (opted in) so existing users keep getting reminders unless they
-- explicitly turn them off.
ALTER TABLE users ADD COLUMN IF NOT EXISTS abandoned_cart_email_opt_out BOOLEAN NOT NULL DEFAULT false;

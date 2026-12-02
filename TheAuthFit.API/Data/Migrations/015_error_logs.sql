-- Application error/warning log: one row per Warning/Error/Critical logged anywhere in the API.
-- Written automatically by Logging/DatabaseLoggerProvider, which taps into the same ILogger<T>
-- every controller and service already takes in its constructor - nothing needs to call this
-- directly, logging normally (e.g. _logger.LogError(ex, "...")) is enough for it to show up here
-- and on the admin "System logs" page (AdminLogsController). Append-only and can grow large over
-- time, so it's pruned periodically rather than kept forever (see AdminLogsController.Clear).
CREATE TABLE IF NOT EXISTS app_error_logs (
    id BIGSERIAL PRIMARY KEY,
    occurred_at timestamptz NOT NULL DEFAULT now(),
    level varchar(20) NOT NULL,
    category varchar(300) NOT NULL,
    message text NOT NULL,
    exception_type varchar(300),
    stack_trace text,
    request_path varchar(500),
    request_method varchar(10)
);

CREATE INDEX IF NOT EXISTS ix_app_error_logs_occurred_at ON app_error_logs (occurred_at DESC);

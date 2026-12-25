-- 履办台账只存各环节的凭证摘要；原件保留在权限隔离的专用模块中。
CREATE TABLE IF NOT EXISTS charter_records (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    applicant_id INTEGER NOT NULL REFERENCES members(id),
    chapter INTEGER NOT NULL, article INTEGER NOT NULL, subject TEXT NOT NULL,
    fields_json TEXT NOT NULL, state TEXT NOT NULL DEFAULT 'Open',
    stage INTEGER NOT NULL DEFAULT 0, revision INTEGER NOT NULL DEFAULT 0,
    created INTEGER NOT NULL, due INTEGER, severity INTEGER NOT NULL DEFAULT 0,
    extended INTEGER NOT NULL DEFAULT 0, known INTEGER
);
CREATE INDEX IF NOT EXISTS ix_charter_owner ON charter_records(applicant_id,id);
CREATE INDEX IF NOT EXISTS ix_charter_queue ON charter_records(chapter,state);
CREATE TABLE IF NOT EXISTS charter_events (
    id INTEGER PRIMARY KEY AUTOINCREMENT, record_id INTEGER NOT NULL REFERENCES charter_records(id),
    actor_id INTEGER NOT NULL REFERENCES members(id), label TEXT NOT NULL, note TEXT NOT NULL, at INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_charter_events ON charter_events(record_id,id);

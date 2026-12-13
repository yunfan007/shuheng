-- 枢衡 PHP 版数据库结构（SQLite）
-- 枚举以字符串存储，时间以 ISO-8601 文本存储。
PRAGMA foreign_keys = ON;

CREATE TABLE IF NOT EXISTS org_units (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  parent_id INTEGER,
  name TEXT DEFAULT '',
  short_name TEXT DEFAULT '',
  code TEXT DEFAULT '',
  type TEXT DEFAULT '',
  description TEXT DEFAULT '',
  level INTEGER,
  sort_order INTEGER,
  is_active INTEGER DEFAULT 0,
  seat_limit INTEGER,
  seat_policy TEXT DEFAULT '',
  selection_mode TEXT DEFAULT '',
  term_months INTEGER,
  max_consecutive_terms INTEGER,
  seat_role_codes TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS members (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  handle TEXT DEFAULT '',
  nickname TEXT DEFAULT '',
  email TEXT DEFAULT '',
  password_hash TEXT DEFAULT '',
  display_name TEXT DEFAULT '',
  org_unit_id INTEGER,
  category TEXT DEFAULT '',
  status TEXT DEFAULT '',
  totp_secret TEXT DEFAULT '',
  totp_enabled INTEGER DEFAULT 0,
  force_password_change INTEGER DEFAULT 0,
  is_founder INTEGER DEFAULT 0,
  contact TEXT DEFAULT '',
  backup_contact TEXT DEFAULT '',
  game_account TEXT DEFAULT '',
  game_id TEXT DEFAULT '',
  specialties TEXT DEFAULT '',
  joined_at TEXT DEFAULT '',
  last_login_at TEXT DEFAULT '',
  deleted_at TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS roles (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  code TEXT DEFAULT '',
  name TEXT DEFAULT '',
  description TEXT DEFAULT '',
  rank INTEGER,
  is_administrative INTEGER DEFAULT 0,
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS appointments (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  member_id INTEGER,
  role_id INTEGER,
  org_unit_id INTEGER,
  appointed_by_member_id INTEGER,
  start_at TEXT DEFAULT '',
  end_at TEXT DEFAULT '',
  term_no INTEGER,
  revoked_at TEXT DEFAULT '',
  note TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS membership_applications (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  applicant_member_id INTEGER,
  category TEXT DEFAULT '',
  target_org_unit_id INTEGER,
  motto TEXT DEFAULT '',
  intents TEXT DEFAULT '',
  referrer TEXT DEFAULT '',
  source TEXT DEFAULT '',
  has_been_expelled INTEGER DEFAULT 0,
  expelled_detail TEXT DEFAULT '',
  identity_verified INTEGER DEFAULT 0,
  verified_by TEXT DEFAULT '',
  status TEXT DEFAULT '',
  decision_note TEXT DEFAULT '',
  decided_at TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS approval_steps (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  application_id INTEGER,
  org_unit_id INTEGER,
  "order" INTEGER,
  decision TEXT DEFAULT '',
  decided_by_member_id INTEGER,
  remark TEXT DEFAULT '',
  decided_at TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS legal_documents (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  kind TEXT DEFAULT '',
  rank TEXT DEFAULT '',
  title TEXT DEFAULT '',
  doc_number TEXT DEFAULT '',
  issuing_org_unit_id INTEGER,
  basis TEXT DEFAULT '',
  status TEXT DEFAULT '',
  summary TEXT DEFAULT '',
  body TEXT DEFAULT '',
  file_path TEXT DEFAULT '',
  published_at TEXT DEFAULT '',
  effective_at TEXT DEFAULT '',
  repealed_at TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS legal_articles (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  document_id INTEGER,
  chapter TEXT DEFAULT '',
  chapter_order INTEGER,
  article_number INTEGER,
  heading TEXT DEFAULT '',
  text TEXT DEFAULT '',
  order_index INTEGER,
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS votes (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  title TEXT DEFAULT '',
  description TEXT DEFAULT '',
  type TEXT DEFAULT '',
  status TEXT DEFAULT '',
  is_anonymous INTEGER DEFAULT 0,
  threshold TEXT DEFAULT '',
  scope TEXT DEFAULT '',
  org_unit_id INTEGER,
  role_code TEXT DEFAULT '',
  quorum_ratio REAL,
  initiated_by_member_id INTEGER,
  deadline TEXT DEFAULT '',
  closed_at TEXT DEFAULT '',
  related_type TEXT DEFAULT '',
  related_id INTEGER,
  total_eligible INTEGER,
  result_summary TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS vote_options (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  vote_id INTEGER,
  text TEXT DEFAULT '',
  value TEXT DEFAULT '',
  sort_order INTEGER,
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS vote_ballots (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  vote_id INTEGER,
  member_id INTEGER,
  option_id INTEGER,
  cast_at TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS proposals (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  code TEXT DEFAULT '',
  title TEXT DEFAULT '',
  body TEXT DEFAULT '',
  type TEXT DEFAULT '',
  status TEXT DEFAULT '',
  proposer_id INTEGER,
  org_unit_id INTEGER,
  target_member_id INTEGER,
  target_sanction TEXT DEFAULT '',
  requires_assent INTEGER DEFAULT 0,
  vote_id INTEGER,
  decision_note TEXT DEFAULT '',
  decided_at TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS elections (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  year INTEGER,
  title TEXT DEFAULT '',
  kind TEXT DEFAULT '',
  org_unit_id INTEGER,
  seat_count INTEGER,
  term_months INTEGER,
  max_consecutive_terms INTEGER,
  status TEXT DEFAULT '',
  vote_id INTEGER,
  start_at TEXT DEFAULT '',
  deadline TEXT DEFAULT '',
  result_json TEXT DEFAULT '',
  result_applied_at TEXT DEFAULT '',
  incumbent_member_id INTEGER,
  heir_member_id INTEGER,
  is_inherited INTEGER DEFAULT 0,
  inherited_at TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS election_candidates (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  election_id INTEGER,
  member_id INTEGER,
  is_nominated INTEGER DEFAULT 0,
  vote_count INTEGER,
  prior_terms INTEGER,
  platform TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS tickets (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  code TEXT DEFAULT '',
  title TEXT DEFAULT '',
  description TEXT DEFAULT '',
  submitter_id INTEGER,
  receiver_org_unit_id INTEGER,
  status TEXT DEFAULT '',
  priority TEXT DEFAULT '',
  handler_id INTEGER,
  resolution TEXT DEFAULT '',
  deadline TEXT DEFAULT '',
  updated_at TEXT DEFAULT '',
  closed_at TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS ticket_updates (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  ticket_id INTEGER,
  member_id INTEGER,
  action TEXT DEFAULT '',
  from_status TEXT DEFAULT '',
  to_status TEXT DEFAULT '',
  remark TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS documents (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  code TEXT DEFAULT '',
  title TEXT DEFAULT '',
  category TEXT DEFAULT '',
  classification TEXT DEFAULT '',
  owner_org_unit_id INTEGER,
  uploader_id INTEGER,
  file_path TEXT DEFAULT '',
  file_name TEXT DEFAULT '',
  file_size INTEGER,
  content_hash TEXT DEFAULT '',
  version TEXT DEFAULT '',
  status TEXT DEFAULT '',
  visibility TEXT DEFAULT '',
  visible_org_unit_ids TEXT DEFAULT '',
  visible_member_ids TEXT DEFAULT '',
  description TEXT DEFAULT '',
  effective_at TEXT DEFAULT '',
  retention_until TEXT DEFAULT '',
  updated_at TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS matter_types (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  code TEXT DEFAULT '',
  name TEXT DEFAULT '',
  category TEXT DEFAULT '',
  description TEXT DEFAULT '',
  form_schema TEXT DEFAULT '',
  number_prefix TEXT DEFAULT '',
  sla_days INTEGER,
  approval_mode TEXT DEFAULT '',
  approver_role_code TEXT DEFAULT '',
  fee_amount REAL,
  fee_note TEXT DEFAULT '',
  certificate_prefix TEXT DEFAULT '',
  requires_attachment INTEGER DEFAULT 0,
  is_active INTEGER DEFAULT 0,
  sort_order INTEGER,
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS matters (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  code TEXT DEFAULT '',
  matter_type_id INTEGER,
  title TEXT DEFAULT '',
  applicant_id INTEGER,
  org_unit_id INTEGER,
  form_data TEXT DEFAULT '',
  status TEXT DEFAULT '',
  current_step INTEGER,
  submitted_at TEXT DEFAULT '',
  deadline TEXT DEFAULT '',
  completed_at TEXT DEFAULT '',
  result TEXT DEFAULT '',
  certificate_no TEXT DEFAULT '',
  receipt_no TEXT DEFAULT '',
  fee_amount REAL,
  fee_status TEXT DEFAULT '',
  archived_at TEXT DEFAULT '',
  archive_ref TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS matter_steps (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  matter_id INTEGER,
  "order" INTEGER,
  org_unit_id INTEGER,
  role_code TEXT DEFAULT '',
  decision TEXT DEFAULT '',
  decided_by_id INTEGER,
  decided_at TEXT DEFAULT '',
  remark TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS matter_attachments (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  matter_id INTEGER,
  file_name TEXT DEFAULT '',
  stored_path TEXT DEFAULT '',
  size INTEGER,
  sha256 TEXT DEFAULT '',
  uploaded_by_id INTEGER,
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS matter_events (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  matter_id INTEGER,
  action TEXT DEFAULT '',
  detail TEXT DEFAULT '',
  by_member_id INTEGER,
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS document_stamps (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  document_id INTEGER,
  stamp_name TEXT DEFAULT '',
  image_path TEXT DEFAULT '',
  pos_x INTEGER,
  pos_y INTEGER,
  page INTEGER,
  applied_by_member_id INTEGER,
  signature TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS document_access_logs (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  document_id INTEGER,
  member_id INTEGER,
  action TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS meetings (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  title TEXT DEFAULT '',
  description TEXT DEFAULT '',
  org_unit_id INTEGER,
  host_id INTEGER,
  status TEXT DEFAULT '',
  scheduled_at TEXT DEFAULT '',
  started_at TEXT DEFAULT '',
  ended_at TEXT DEFAULT '',
  agenda TEXT DEFAULT '',
  minutes TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS meeting_participants (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  meeting_id INTEGER,
  member_id INTEGER,
  is_host INTEGER DEFAULT 0,
  is_muted INTEGER DEFAULT 0,
  joined_at TEXT DEFAULT '',
  left_at TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS meeting_messages (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  meeting_id INTEGER,
  member_id INTEGER,
  content TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS notifications (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  member_id INTEGER,
  title TEXT DEFAULT '',
  content TEXT DEFAULT '',
  type TEXT DEFAULT '',
  related_type TEXT DEFAULT '',
  related_id INTEGER,
  is_read INTEGER DEFAULT 0,
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS audit_logs (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  member_id INTEGER,
  action TEXT DEFAULT '',
  category TEXT DEFAULT '',
  detail TEXT DEFAULT '',
  ip_address TEXT DEFAULT '',
  user_agent TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS settings (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  key TEXT DEFAULT '',
  value TEXT DEFAULT '',
  updated_at TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS gpg_keys (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  owner_type TEXT DEFAULT '',
  owner_id INTEGER,
  key_type TEXT DEFAULT '',
  key_data TEXT DEFAULT '',
  encrypted_key_data TEXT DEFAULT '',
  fingerprint TEXT DEFAULT '',
  key_id TEXT DEFAULT '',
  algorithm TEXT DEFAULT '',
  updated_at TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS challenges (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  member_id INTEGER,
  purpose TEXT DEFAULT '',
  value TEXT DEFAULT '',
  expires_at TEXT DEFAULT '',
  consumed_at TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS certifications (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  code TEXT DEFAULT '',
  name TEXT DEFAULT '',
  category TEXT DEFAULT '',
  basis TEXT DEFAULT '',
  description TEXT DEFAULT '',
  is_active INTEGER DEFAULT 0,
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS certification_levels (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  certification_id INTEGER,
  name TEXT DEFAULT '',
  rank INTEGER,
  prerequisite_level TEXT DEFAULT '',
  valid_months INTEGER,
  pass_score INTEGER,
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS certification_subjects (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  certification_id INTEGER,
  name TEXT DEFAULT '',
  description TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS certification_holders (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  certification_id INTEGER,
  level_id INTEGER,
  member_id INTEGER,
  certificate_no TEXT DEFAULT '',
  issued_at TEXT DEFAULT '',
  expires_at TEXT DEFAULT '',
  status TEXT DEFAULT '',
  status_reason TEXT DEFAULT '',
  revoked_at TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS exam_papers (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  title TEXT DEFAULT '',
  type TEXT DEFAULT '',
  certification_id INTEGER,
  duration_minutes INTEGER,
  total_score INTEGER,
  pass_score INTEGER,
  status TEXT DEFAULT '',
  basis TEXT DEFAULT '',
  approved_at TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS exam_questions (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  paper_id INTEGER,
  section TEXT DEFAULT '',
  number INTEGER,
  stem TEXT DEFAULT '',
  options_json TEXT DEFAULT '',
  answer TEXT DEFAULT '',
  score REAL,
  cloze_group TEXT DEFAULT '',
  explanation TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS exam_sessions (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  paper_id INTEGER,
  title TEXT DEFAULT '',
  starts_at TEXT DEFAULT '',
  ends_at TEXT DEFAULT '',
  status TEXT DEFAULT '',
  entry_url TEXT DEFAULT '',
  venue TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS exam_registrations (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  session_id INTEGER,
  member_id INTEGER,
  is_retake INTEGER DEFAULT 0,
  attempt_no INTEGER,
  level_rank INTEGER,
  status TEXT DEFAULT '',
  ticket_no TEXT DEFAULT '',
  contact TEXT DEFAULT '',
  note TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS exam_attempts (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  registration_id INTEGER,
  started_at TEXT DEFAULT '',
  submitted_at TEXT DEFAULT '',
  objective_score REAL,
  subjective_score REAL,
  total_score REAL,
  passed INTEGER DEFAULT 0,
  grader_id INTEGER,
  graded_at TEXT DEFAULT '',
  answers_json TEXT DEFAULT '',
  status TEXT DEFAULT '',
  remark TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS book_numbers (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  number TEXT DEFAULT '',
  language_code INTEGER,
  content_code INTEGER,
  year INTEGER,
  serial INTEGER,
  title TEXT DEFAULT '',
  language TEXT DEFAULT '',
  category TEXT DEFAULT '',
  word_count INTEGER,
  first_print_year INTEGER,
  applicant_org_unit_id INTEGER,
  applicant_member_id INTEGER,
  status TEXT DEFAULT '',
  allocated_at TEXT DEFAULT '',
  deadline TEXT DEFAULT '',
  note TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS code_table_entries (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  table_type TEXT DEFAULT '',
  code INTEGER,
  label TEXT DEFAULT '',
  description TEXT DEFAULT '',
  is_active INTEGER DEFAULT 0,
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS qualifications (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  member_id INTEGER,
  level TEXT DEFAULT '',
  status TEXT DEFAULT '',
  deposit_amount REAL,
  deposit_status TEXT DEFAULT '',
  experience TEXT DEFAULT '',
  statement TEXT DEFAULT '',
  reviewer_id INTEGER,
  review_note TEXT DEFAULT '',
  reviewed_at TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS escort_tasks (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  code TEXT DEFAULT '',
  title TEXT DEFAULT '',
  game TEXT DEFAULT '',
  category TEXT DEFAULT '',
  description TEXT DEFAULT '',
  client_name TEXT DEFAULT '',
  required_level TEXT DEFAULT '',
  reward REAL,
  deposit REAL,
  taker_id INTEGER,
  dispatcher_id INTEGER,
  status TEXT DEFAULT '',
  deadline TEXT DEFAULT '',
  started_at TEXT DEFAULT '',
  completed_at TEXT DEFAULT '',
  acceptance_note TEXT DEFAULT '',
  rating INTEGER,
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS task_events (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  task_id INTEGER,
  member_id INTEGER,
  action TEXT DEFAULT '',
  remark TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS funding_requests (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  code TEXT DEFAULT '',
  applicant_member_id INTEGER,
  org_unit_id INTEGER,
  purpose TEXT DEFAULT '',
  amount REAL,
  amount_in_words TEXT DEFAULT '',
  items_json TEXT DEFAULT '',
  basis TEXT DEFAULT '',
  status TEXT DEFAULT '',
  org_opinion TEXT DEFAULT '',
  committee_opinion TEXT DEFAULT '',
  bureau_opinion TEXT DEFAULT '',
  payment_method TEXT DEFAULT '',
  paid_at TEXT DEFAULT '',
  paid_by TEXT DEFAULT '',
  updated_at TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS discipline_cases (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  code TEXT DEFAULT '',
  type TEXT DEFAULT '',
  subject_member_id INTEGER,
  complainant_id INTEGER,
  complainant_handle TEXT DEFAULT '',
  summary TEXT DEFAULT '',
  evidence TEXT DEFAULT '',
  status TEXT DEFAULT '',
  investigator_id INTEGER,
  hearing_at TEXT DEFAULT '',
  sanction_type TEXT DEFAULT '',
  decision TEXT DEFAULT '',
  decision_basis TEXT DEFAULT '',
  decided_at TEXT DEFAULT '',
  is_anonymous_complainant INTEGER DEFAULT 0,
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS appeals (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  case_id INTEGER,
  member_id INTEGER,
  content TEXT DEFAULT '',
  status TEXT DEFAULT '',
  reviewed_by_member_id INTEGER,
  decision TEXT DEFAULT '',
  decided_at TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_org_units_code ON org_units (code);
CREATE UNIQUE INDEX IF NOT EXISTS ux_members_email ON members (email);
CREATE UNIQUE INDEX IF NOT EXISTS ux_roles_code ON roles (code);
CREATE UNIQUE INDEX IF NOT EXISTS ux_legal_articles_document_id_article_number ON legal_articles (document_id, article_number);
CREATE UNIQUE INDEX IF NOT EXISTS ux_proposals_code ON proposals (code);
CREATE UNIQUE INDEX IF NOT EXISTS ux_tickets_code ON tickets (code);
CREATE UNIQUE INDEX IF NOT EXISTS ux_documents_code ON documents (code);
CREATE UNIQUE INDEX IF NOT EXISTS ux_matter_types_code ON matter_types (code);
CREATE UNIQUE INDEX IF NOT EXISTS ux_matters_code ON matters (code);
CREATE UNIQUE INDEX IF NOT EXISTS ux_book_numbers_number ON book_numbers (number);
CREATE UNIQUE INDEX IF NOT EXISTS ux_code_table_entries_table_type_code ON code_table_entries (table_type, code);
CREATE UNIQUE INDEX IF NOT EXISTS ux_funding_requests_code ON funding_requests (code);
CREATE UNIQUE INDEX IF NOT EXISTS ux_discipline_cases_code ON discipline_cases (code);
CREATE UNIQUE INDEX IF NOT EXISTS ux_certifications_code ON certifications (code);
CREATE UNIQUE INDEX IF NOT EXISTS ux_certification_holders_certificate_no ON certification_holders (certificate_no);
CREATE UNIQUE INDEX IF NOT EXISTS ux_exam_questions_paper_id_section_number ON exam_questions (paper_id, section, number);
CREATE UNIQUE INDEX IF NOT EXISTS ux_certification_levels_certification_id_rank ON certification_levels (certification_id, rank);
CREATE UNIQUE INDEX IF NOT EXISTS ux_election_candidates_election_id_member_id ON election_candidates (election_id, member_id);
CREATE UNIQUE INDEX IF NOT EXISTS ux_vote_ballots_vote_id_member_id ON vote_ballots (vote_id, member_id);
CREATE INDEX IF NOT EXISTS ix_org_units_parent_id ON org_units (parent_id);
CREATE INDEX IF NOT EXISTS ix_members_status ON members (status);
CREATE INDEX IF NOT EXISTS ix_members_category ON members (category);
CREATE INDEX IF NOT EXISTS ix_members_org_unit_id ON members (org_unit_id);
CREATE INDEX IF NOT EXISTS ix_appointments_member_id ON appointments (member_id);
CREATE INDEX IF NOT EXISTS ix_appointments_role_id ON appointments (role_id);
CREATE INDEX IF NOT EXISTS ix_appointments_org_unit_id ON appointments (org_unit_id);
CREATE INDEX IF NOT EXISTS ix_legal_documents_kind ON legal_documents (kind);
CREATE INDEX IF NOT EXISTS ix_legal_documents_status ON legal_documents (status);
CREATE INDEX IF NOT EXISTS ix_legal_documents_doc_number ON legal_documents (doc_number);
CREATE INDEX IF NOT EXISTS ix_legal_articles_chapter ON legal_articles (chapter);
CREATE INDEX IF NOT EXISTS ix_votes_status ON votes (status);
CREATE INDEX IF NOT EXISTS ix_votes_deadline ON votes (deadline);
CREATE INDEX IF NOT EXISTS ix_proposals_status ON proposals (status);
CREATE INDEX IF NOT EXISTS ix_elections_year ON elections (year);
CREATE INDEX IF NOT EXISTS ix_elections_title ON elections (title);
CREATE INDEX IF NOT EXISTS ix_elections_kind ON elections (kind);
CREATE INDEX IF NOT EXISTS ix_tickets_status ON tickets (status);
CREATE INDEX IF NOT EXISTS ix_tickets_deadline ON tickets (deadline);
CREATE INDEX IF NOT EXISTS ix_documents_owner_org_unit_id ON documents (owner_org_unit_id);
CREATE INDEX IF NOT EXISTS ix_documents_status ON documents (status);
CREATE INDEX IF NOT EXISTS ix_documents_classification ON documents (classification);
CREATE INDEX IF NOT EXISTS ix_meetings_scheduled_at ON meetings (scheduled_at);
CREATE INDEX IF NOT EXISTS ix_notifications_member_id ON notifications (member_id);
CREATE INDEX IF NOT EXISTS ix_notifications_is_read ON notifications (is_read);
CREATE INDEX IF NOT EXISTS ix_audit_logs_created_at ON audit_logs (created_at);
CREATE INDEX IF NOT EXISTS ix_audit_logs_category ON audit_logs (category);
CREATE INDEX IF NOT EXISTS ix_audit_logs_action ON audit_logs (action);
CREATE INDEX IF NOT EXISTS ix_matters_status ON matters (status);
CREATE INDEX IF NOT EXISTS ix_matters_submitted_at ON matters (submitted_at);
CREATE INDEX IF NOT EXISTS ix_matters_applicant_id ON matters (applicant_id);
CREATE INDEX IF NOT EXISTS ix_matters_org_unit_id ON matters (org_unit_id);
CREATE INDEX IF NOT EXISTS ix_matter_steps_matter_id ON matter_steps (matter_id);
CREATE INDEX IF NOT EXISTS ix_matter_steps_order ON matter_steps ("order");
CREATE INDEX IF NOT EXISTS ix_matter_attachments_matter_id ON matter_attachments (matter_id);
CREATE INDEX IF NOT EXISTS ix_matter_events_matter_id ON matter_events (matter_id);
CREATE INDEX IF NOT EXISTS ix_matter_events_created_at ON matter_events (created_at);
CREATE INDEX IF NOT EXISTS ix_certification_holders_member_id ON certification_holders (member_id);
CREATE INDEX IF NOT EXISTS ix_certification_holders_certification_id ON certification_holders (certification_id);
CREATE INDEX IF NOT EXISTS ix_certification_holders_status ON certification_holders (status);
CREATE INDEX IF NOT EXISTS ix_exam_sessions_starts_at ON exam_sessions (starts_at);
CREATE INDEX IF NOT EXISTS ix_exam_registrations_session_id ON exam_registrations (session_id);
CREATE INDEX IF NOT EXISTS ix_exam_registrations_member_id ON exam_registrations (member_id);
CREATE INDEX IF NOT EXISTS ix_exam_registrations_ticket_no ON exam_registrations (ticket_no);
CREATE INDEX IF NOT EXISTS ix_funding_requests_status ON funding_requests (status);
CREATE INDEX IF NOT EXISTS ix_discipline_cases_status ON discipline_cases (status);
CREATE INDEX IF NOT EXISTS ix_qualifications_member_id ON qualifications (member_id);
CREATE INDEX IF NOT EXISTS ix_qualifications_status ON qualifications (status);
CREATE INDEX IF NOT EXISTS ix_escort_tasks_status ON escort_tasks (status);
CREATE INDEX IF NOT EXISTS ix_escort_tasks_deadline ON escort_tasks (deadline);
CREATE INDEX IF NOT EXISTS ix_book_numbers_year ON book_numbers (year);
CREATE INDEX IF NOT EXISTS ix_book_numbers_language_code ON book_numbers (language_code);
CREATE INDEX IF NOT EXISTS ix_book_numbers_content_code ON book_numbers (content_code);
CREATE INDEX IF NOT EXISTS ix_book_numbers_serial ON book_numbers (serial);
CREATE TABLE IF NOT EXISTS login_attempts (
  attempt_key TEXT PRIMARY KEY,
  count INTEGER NOT NULL DEFAULT 0,
  reset_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS sequences (
  scope TEXT PRIMARY KEY,
  value INTEGER NOT NULL DEFAULT 0
);




-- ── 司法程序扩展（与 ASP.NET 版字段语义一致） ──
CREATE TABLE IF NOT EXISTS judicial_case_meta (
  case_id INTEGER PRIMARY KEY,
  procedure_level TEXT DEFAULT 'Normal',
  offense_code TEXT DEFAULT '',
  offense_name TEXT DEFAULT '',
  charges_json TEXT DEFAULT '[]',
  proposed_sanction TEXT DEFAULT 'None',
  fine_amount REAL DEFAULT 0,
  suspension_days INTEGER DEFAULT 0,
  confiscation INTEGER DEFAULT 0,
  unwelcome_months INTEGER DEFAULT 0,
  guarantee_required INTEGER DEFAULT 0,
  prosecutor_id INTEGER,
  prosecution_status TEXT DEFAULT 'None',
  prosecution_decision TEXT DEFAULT '',
  accepted_at TEXT DEFAULT '',
  indicted_at TEXT DEFAULT '',
  indictment_served_at TEXT DEFAULT '',
  notice_served_at TEXT DEFAULT '',
  trial_started_at TEXT DEFAULT '',
  judgment_at TEXT DEFAULT '',
  judgment_published_at TEXT DEFAULT '',
  appeal_deadline TEXT DEFAULT '',
  appeal_waived INTEGER DEFAULT 0,
  effective_at TEXT DEFAULT '',
  execution_started_at TEXT DEFAULT '',
  execution_completed_at TEXT DEFAULT '',
  closed_at TEXT DEFAULT '',
  judgment_no TEXT DEFAULT '',
  judgment_summary TEXT DEFAULT '',
  judgment_reasoning TEXT DEFAULT '',
  defense_agent_id INTEGER,
  defense_statement TEXT DEFAULT '',
  trial_panel_size INTEGER DEFAULT 0,
  is_published INTEGER DEFAULT 0,
  public_summary TEXT DEFAULT '',
  pardon_id INTEGER,
  mediation_id INTEGER,
  procedure_note TEXT DEFAULT ''
);

CREATE TABLE IF NOT EXISTS judicial_panel_members (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  case_id INTEGER NOT NULL,
  member_id INTEGER NOT NULL,
  role TEXT DEFAULT 'Judge',
  vote TEXT DEFAULT '',
  opinion TEXT DEFAULT '',
  is_recused INTEGER DEFAULT 0,
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS judicial_evidence (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  case_id INTEGER NOT NULL,
  exhibit_no TEXT DEFAULT '',
  type TEXT DEFAULT 'Other',
  title TEXT DEFAULT '',
  source TEXT DEFAULT '',
  description TEXT DEFAULT '',
  file_path TEXT DEFAULT '',
  hash TEXT DEFAULT '',
  collected_by_id INTEGER,
  collected_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
  admissibility TEXT DEFAULT 'Pending',
  examination_note TEXT DEFAULT '',
  examined_at TEXT DEFAULT '',
  is_sealed INTEGER DEFAULT 0
);

CREATE TABLE IF NOT EXISTS judicial_hearings (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  case_id INTEGER NOT NULL,
  scheduled_at TEXT NOT NULL,
  held_at TEXT DEFAULT '',
  presided_by_id INTEGER,
  participants TEXT DEFAULT '',
  is_public INTEGER DEFAULT 1,
  transcript TEXT DEFAULT '',
  statements TEXT DEFAULT '',
  evidence_note TEXT DEFAULT '',
  final_statement TEXT DEFAULT '',
  absent_note TEXT DEFAULT '',
  signed_by_id INTEGER,
  signed_at TEXT DEFAULT ''
);

CREATE TABLE IF NOT EXISTS judicial_service_records (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  case_id INTEGER NOT NULL,
  doc_type TEXT DEFAULT '',
  method TEXT DEFAULT 'Platform',
  served_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
  receipt TEXT DEFAULT '',
  deadline TEXT DEFAULT '',
  note TEXT DEFAULT '',
  served_by_id INTEGER
);

CREATE TABLE IF NOT EXISTS judicial_executions (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  case_id INTEGER NOT NULL,
  status TEXT DEFAULT 'Pending',
  measures TEXT DEFAULT '',
  fine_amount REAL DEFAULT 0,
  fine_paid REAL DEFAULT 0,
  suspended_until TEXT DEFAULT '',
  started_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
  completed_at TEXT DEFAULT '',
  note TEXT DEFAULT '',
  published_at TEXT DEFAULT '',
  created_by_id INTEGER
);

CREATE TABLE IF NOT EXISTS execution_objections (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  execution_id INTEGER NOT NULL,
  member_id INTEGER NOT NULL,
  reason TEXT DEFAULT '',
  status TEXT DEFAULT 'Pending',
  decision TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
  decided_at TEXT DEFAULT '',
  decided_by_id INTEGER
);

CREATE TABLE IF NOT EXISTS mediation_cases (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  code TEXT DEFAULT '',
  applicant_id INTEGER NOT NULL,
  respondent_id INTEGER NOT NULL,
  subject TEXT DEFAULT '',
  status TEXT DEFAULT 'Requested',
  mediator_id INTEGER,
  agreement TEXT DEFAULT '',
  failure_note TEXT DEFAULT '',
  related_case_id INTEGER,
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
  closed_at TEXT DEFAULT ''
);

CREATE TABLE IF NOT EXISTS pardon_orders (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  code TEXT DEFAULT '',
  type TEXT DEFAULT 'Special',
  target_member_id INTEGER,
  scope TEXT DEFAULT '',
  reason TEXT DEFAULT '',
  effective_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
  order_text TEXT DEFAULT '',
  case_id INTEGER,
  created_by_id INTEGER NOT NULL,
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS judicial_protests (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  code TEXT DEFAULT '',
  inspector_id INTEGER NOT NULL,
  scope TEXT DEFAULT '',
  grounds TEXT DEFAULT '',
  status TEXT DEFAULT 'Filed',
  decision TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
  decided_at TEXT DEFAULT '',
  decided_by_id INTEGER
);

CREATE TABLE IF NOT EXISTS recusal_requests (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  case_id INTEGER,
  target_member_id INTEGER NOT NULL,
  requested_by_id INTEGER NOT NULL,
  reason TEXT DEFAULT '',
  status TEXT DEFAULT 'Requested',
  decision TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
  decided_at TEXT DEFAULT '',
  decided_by_id INTEGER
);

CREATE TABLE IF NOT EXISTS offense_definitions (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  code TEXT DEFAULT '',
  name TEXT DEFAULT '',
  article TEXT DEFAULT '',
  min_sanction TEXT DEFAULT 'Warning',
  max_sanction TEXT DEFAULT 'Warning',
  fine_min REAL DEFAULT 0,
  fine_max REAL DEFAULT 0,
  suspension_min_days INTEGER DEFAULT 0,
  suspension_max_days INTEGER DEFAULT 0,
  allows_confiscation INTEGER DEFAULT 0,
  allows_expulsion INTEGER DEFAULT 0,
  allows_unwelcome_list INTEGER DEFAULT 0,
  is_active INTEGER DEFAULT 1,
  notes TEXT DEFAULT ''
);

CREATE TABLE IF NOT EXISTS unwelcome_list_entries (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  member_id INTEGER NOT NULL,
  case_id INTEGER,
  reason TEXT DEFAULT '',
  start_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
  end_at TEXT DEFAULT '',
  is_active INTEGER DEFAULT 1,
  removed_at TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS judicial_events (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  case_id INTEGER NOT NULL,
  stage TEXT DEFAULT '',
  action TEXT DEFAULT '',
  actor_id INTEGER,
  detail TEXT DEFAULT '',
  created_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);

CREATE TABLE IF NOT EXISTS judicial_participants (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  case_id INTEGER NOT NULL,
  member_id INTEGER,
  role TEXT DEFAULT 'Defendant',
  name TEXT DEFAULT '',
  note TEXT DEFAULT ''
);

CREATE TABLE IF NOT EXISTS judicial_appeals (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  case_id INTEGER NOT NULL,
  member_id INTEGER NOT NULL,
  kind TEXT DEFAULT 'Appeal',
  content TEXT DEFAULT '',
  grounds TEXT DEFAULT '',
  original_decision TEXT DEFAULT '',
  status TEXT DEFAULT 'Pending',
  decision_type TEXT DEFAULT 'Pending',
  decision TEXT DEFAULT '',
  reviewed_by_member_id INTEGER,
  filed_at TEXT DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
  deadline TEXT DEFAULT '',
  decided_at TEXT DEFAULT '',
  hearing_note TEXT DEFAULT ''
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_judicial_case_meta_case_id ON judicial_case_meta (case_id);
CREATE UNIQUE INDEX IF NOT EXISTS ux_judicial_panel_case_member ON judicial_panel_members (case_id, member_id);
CREATE UNIQUE INDEX IF NOT EXISTS ux_judicial_evidence_case_no ON judicial_evidence (case_id, exhibit_no);
CREATE INDEX IF NOT EXISTS ix_judicial_appeals_case_status ON judicial_appeals (case_id, status);
CREATE INDEX IF NOT EXISTS ix_judicial_events_case ON judicial_events (case_id);

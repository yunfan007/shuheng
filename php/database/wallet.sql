-- 余额和流水只用整数分；旧库启动时也补齐职务定义，但不为任何人自动授权。
INSERT INTO roles(code, name, rank, is_administrative, description)
VALUES ('FINANCE', '财务人员', 60, 0, '办理充值卡发行与作废，不授予行政管理权。'),
       ('SYSTEM_ADMIN', '系统管理员', 85, 1, '办理平台管理与充值卡管理。')
ON CONFLICT(code) DO NOTHING;

CREATE TABLE IF NOT EXISTS wallet_accounts (
  member_id INTEGER PRIMARY KEY REFERENCES members(id),
  balance_cents INTEGER NOT NULL DEFAULT 0
    CHECK(typeof(balance_cents) = 'integer' AND balance_cents BETWEEN 0 AND 1000000000000)
);

CREATE TABLE IF NOT EXISTS wallet_cards (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  batch_id TEXT NOT NULL CHECK(length(batch_id) = 32),
  ordinal INTEGER NOT NULL CHECK(ordinal BETWEEN 1 AND 100),
  card_hash TEXT NOT NULL UNIQUE CHECK(length(card_hash) = 64),
  amount_cents INTEGER NOT NULL CHECK(typeof(amount_cents) = 'integer' AND amount_cents BETWEEN 1 AND 100000000),
  issued_by_id INTEGER NOT NULL REFERENCES members(id),
  created_at TEXT NOT NULL,
  expires_at TEXT NOT NULL CHECK(expires_at > created_at),
  redeemed_by_id INTEGER REFERENCES members(id),
  redeemed_at TEXT,
  voided_by_id INTEGER REFERENCES members(id),
  voided_at TEXT,
  UNIQUE(batch_id, ordinal),
  CHECK((redeemed_at IS NULL) = (redeemed_by_id IS NULL)),
  CHECK((voided_at IS NULL) = (voided_by_id IS NULL)),
  CHECK(redeemed_at IS NULL OR voided_at IS NULL)
);

-- 新事项在提交时锁定公示内容，收款时补记电子票据；历史事项没有该行时仍按原申请金额办理。
CREATE TABLE IF NOT EXISTS matter_charges (
  matter_id INTEGER PRIMARY KEY REFERENCES matters(id),
  project TEXT NOT NULL,
  basis TEXT NOT NULL CHECK(length(trim(basis)) > 0),
  collector TEXT NOT NULL,
  amount_cents INTEGER NOT NULL CHECK(typeof(amount_cents) = 'integer' AND amount_cents BETWEEN 1 AND 100000000),
  receipt_no TEXT UNIQUE,
  method TEXT CHECK(method IN ('wallet', 'manual')),
  payer TEXT,
  handler TEXT,
  paid_at TEXT,
  CHECK((receipt_no IS NULL AND method IS NULL AND paid_at IS NULL)
     OR (receipt_no IS NOT NULL AND method IS NOT NULL AND paid_at IS NOT NULL AND payer IS NOT NULL AND handler IS NOT NULL))
);

CREATE TABLE IF NOT EXISTS wallet_entries (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  member_id INTEGER NOT NULL REFERENCES wallet_accounts(member_id),
  amount_cents INTEGER NOT NULL CHECK(typeof(amount_cents) = 'integer' AND amount_cents BETWEEN -100000000 AND 100000000),
  balance_cents INTEGER NOT NULL CHECK(typeof(balance_cents) = 'integer' AND balance_cents BETWEEN 0 AND 1000000000000),
  card_id INTEGER UNIQUE REFERENCES wallet_cards(id),
  matter_id INTEGER UNIQUE REFERENCES matters(id),
  receipt_no TEXT UNIQUE REFERENCES matter_charges(receipt_no),
  created_at TEXT NOT NULL,
  CHECK((amount_cents > 0 AND card_id IS NOT NULL AND matter_id IS NULL AND receipt_no IS NULL)
     OR (amount_cents < 0 AND card_id IS NULL AND matter_id IS NOT NULL AND receipt_no IS NOT NULL))
);
CREATE INDEX IF NOT EXISTS ix_wallet_entries_member ON wallet_entries(member_id, id DESC);

-- 仅追加版本，不根据当前类型配置重写售出的票据。旧库保留原始借记表和唯一约束。
CREATE TABLE IF NOT EXISTS fee_notices (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  type_id INTEGER NOT NULL REFERENCES matter_types(id), publisher_id INTEGER NOT NULL REFERENCES members(id),
  kind TEXT NOT NULL, project TEXT NOT NULL, basis TEXT NOT NULL, terms TEXT NOT NULL,
  amount_cents INTEGER NOT NULL CHECK(amount_cents BETWEEN 0 AND 5000),
  published_at TEXT NOT NULL, effective_at TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_notice_type ON fee_notices(type_id, id DESC);

-- 一案一决定。仅有原钱包借记的退款才带余额，其它操作（特别是线下凭证）不能给钱包增资。
CREATE TABLE IF NOT EXISTS fee_cases (
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  matter_id INTEGER NOT NULL REFERENCES matters(id), applicant_id INTEGER NOT NULL REFERENCES members(id),
  kind TEXT NOT NULL CHECK(kind IN ('Relief','Review','Refund')),
  amount_cents INTEGER NOT NULL CHECK(amount_cents BETWEEN 0 AND 100000000), reason TEXT NOT NULL,
  status TEXT NOT NULL DEFAULT 'Pending' CHECK(status IN ('Pending','Approved','Rejected')),
  created_at TEXT NOT NULL, due_at TEXT NOT NULL, decided_by_id INTEGER REFERENCES members(id),
  decided_at TEXT, decision TEXT, voucher TEXT UNIQUE, balance_cents INTEGER,
  CHECK(applicant_id <> decided_by_id),
  CHECK(balance_cents IS NULL OR (kind='Refund' AND status='Approved' AND balance_cents >= 0))
);
CREATE UNIQUE INDEX IF NOT EXISTS ix_fee_pending ON fee_cases(matter_id) WHERE status='Pending';
CREATE INDEX IF NOT EXISTS ix_fee_matter ON fee_cases(matter_id,status);
CREATE INDEX IF NOT EXISTS ix_fee_member ON fee_cases(applicant_id,decided_at);

-- 每个会员至多一行，换会话、切换 PHP 进程都不会重新获得次数。
CREATE TABLE IF NOT EXISTS wallet_redeem_limits (
  member_id INTEGER PRIMARY KEY REFERENCES members(id) ON DELETE CASCADE,
  attempts INTEGER NOT NULL, reset_at INTEGER NOT NULL
);

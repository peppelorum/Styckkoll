CREATE TABLE source_document (
    id INTEGER PRIMARY KEY,
    source TEXT NOT NULL CHECK (source IN ('invoice', 'inbox')),
    source_id TEXT NOT NULL,
    supplier_key TEXT NOT NULL,
    supplier_name TEXT NOT NULL,
    invoice_number TEXT,
    invoice_date TEXT,
    currency TEXT,
    exchange_rate TEXT,
    is_credit INTEGER NOT NULL DEFAULT 0 CHECK (is_credit IN (0, 1)),
    credited_invoice_id TEXT,
    linked_invoice_id TEXT,
    status TEXT NOT NULL,
    UNIQUE (source, source_id)
) STRICT;

CREATE TABLE source_line (
    document_id INTEGER NOT NULL REFERENCES source_document(id) ON DELETE CASCADE,
    line_index INTEGER NOT NULL,
    description TEXT NOT NULL,
    quantity TEXT,
    unit TEXT,
    unit_price TEXT,
    line_total TEXT,
    PRIMARY KEY (document_id, line_index)
) STRICT;

CREATE TABLE article_alias (
    id INTEGER PRIMARY KEY,
    supplier_key TEXT NOT NULL,
    pattern TEXT NOT NULL CHECK (length(trim(pattern)) > 0),
    article_id INTEGER REFERENCES article(id),
    factor TEXT NOT NULL,
    UNIQUE (supplier_key, pattern)
) STRICT;

CREATE TABLE sale (
    id TEXT PRIMARY KEY,
    invoice_id TEXT NOT NULL,
    product_id INTEGER NOT NULL REFERENCES product(id),
    quantity TEXT NOT NULL,
    unit_price_sek TEXT,
    sale_date TEXT NOT NULL,
    paid INTEGER NOT NULL CHECK (paid IN (0, 1))
) STRICT;

CREATE TABLE build (
    id INTEGER PRIMARY KEY,
    product_id INTEGER NOT NULL REFERENCES product(id),
    quantity INTEGER NOT NULL CHECK (quantity > 0),
    date TEXT NOT NULL,
    note TEXT
) STRICT;

CREATE TABLE stock_count (
    article_id INTEGER NOT NULL REFERENCES article(id),
    date TEXT NOT NULL,
    quantity TEXT NOT NULL,
    PRIMARY KEY (article_id, date)
) STRICT;

CREATE TABLE settings (
    key TEXT PRIMARY KEY,
    value TEXT NOT NULL
) STRICT;

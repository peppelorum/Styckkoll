CREATE TABLE article (
    id INTEGER PRIMARY KEY,
    name TEXT NOT NULL UNIQUE CHECK (length(trim(name)) > 0),
    unit TEXT NOT NULL CHECK (length(trim(unit)) > 0),
    stocked INTEGER NOT NULL DEFAULT 1 CHECK (stocked IN (0, 1))
) STRICT;

CREATE TABLE product (
    id INTEGER PRIMARY KEY,
    name TEXT NOT NULL UNIQUE CHECK (length(trim(name)) > 0),
    parent_product_id INTEGER REFERENCES product(id),
    accounted_article_id TEXT,
    list_price_sek TEXT CHECK (
        list_price_sek IS NULL OR (
            list_price_sek GLOB '*[0-9]*' AND list_price_sek NOT GLOB '*[^0-9.]*'
            AND list_price_sek NOT GLOB '*.*.*' AND CAST(list_price_sek AS REAL) >= 0
        )
    ),
    consume_on TEXT NOT NULL DEFAULT 'both' CHECK (consume_on IN ('paid_order', 'build', 'both')),
    CHECK (parent_product_id IS NULL OR parent_product_id <> id)
) STRICT;

CREATE TABLE recipe (
    id INTEGER PRIMARY KEY,
    product_id INTEGER NOT NULL REFERENCES product(id),
    version INTEGER NOT NULL CHECK (version > 0),
    valid_from TEXT CHECK (
        valid_from IS NULL OR (
            valid_from GLOB '[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]'
            AND date(valid_from, '+0 days') IS valid_from
        )
    ),
    source TEXT,
    UNIQUE (product_id, version),
    UNIQUE (product_id, valid_from)
) STRICT;

CREATE TABLE recipe_line (
    recipe_id INTEGER NOT NULL REFERENCES recipe(id),
    article_id INTEGER NOT NULL REFERENCES article(id),
    quantity TEXT NOT NULL CHECK (
        quantity GLOB '*[0-9]*' AND quantity NOT GLOB '*[^0-9.]*'
        AND quantity NOT GLOB '*.*.*' AND CAST(quantity AS REAL) > 0
    ),
    waste_pct TEXT NOT NULL DEFAULT '0' CHECK (
        waste_pct GLOB '*[0-9]*' AND waste_pct NOT GLOB '*[^0-9.]*'
        AND waste_pct NOT GLOB '*.*.*' AND CAST(waste_pct AS REAL) >= 0
    ),
    source_status TEXT,
    included INTEGER NOT NULL CHECK (included IN (0, 1)),
    note TEXT,
    PRIMARY KEY (recipe_id, article_id)
) STRICT;

CREATE TABLE article_offer (
    id INTEGER PRIMARY KEY,
    article_id INTEGER NOT NULL REFERENCES article(id),
    supplier_name TEXT,
    package_quantity TEXT NOT NULL CHECK (
        package_quantity GLOB '*[0-9]*' AND package_quantity NOT GLOB '*[^0-9.]*'
        AND package_quantity NOT GLOB '*.*.*' AND CAST(package_quantity AS REAL) > 0
    ),
    package_price_ex_vat TEXT CHECK (
        package_price_ex_vat IS NULL OR (
            package_price_ex_vat GLOB '*[0-9]*' AND package_price_ex_vat NOT GLOB '*[^0-9.]*'
            AND package_price_ex_vat NOT GLOB '*.*.*' AND CAST(package_price_ex_vat AS REAL) >= 0
        )
    ),
    currency TEXT NOT NULL CHECK (currency GLOB '[A-Z][A-Z][A-Z]'),
    estimated INTEGER NOT NULL CHECK (estimated IN (0, 1)),
    source TEXT,
    note TEXT
) STRICT;

CREATE TRIGGER recipe_published_no_update
BEFORE UPDATE ON recipe WHEN OLD.valid_from IS NOT NULL
BEGIN
    SELECT RAISE(ABORT, 'Published recipes cannot be changed');
END;

CREATE TRIGGER recipe_published_no_delete
BEFORE DELETE ON recipe WHEN OLD.valid_from IS NOT NULL
BEGIN
    SELECT RAISE(ABORT, 'Published recipes cannot be deleted');
END;

CREATE TRIGGER recipe_line_published_no_insert
BEFORE INSERT ON recipe_line
WHEN (SELECT valid_from FROM recipe WHERE id = NEW.recipe_id) IS NOT NULL
BEGIN
    SELECT RAISE(ABORT, 'Published recipe lines cannot be changed');
END;

CREATE TRIGGER recipe_line_published_no_update
BEFORE UPDATE ON recipe_line
WHEN (SELECT valid_from FROM recipe WHERE id = OLD.recipe_id) IS NOT NULL
  OR (SELECT valid_from FROM recipe WHERE id = NEW.recipe_id) IS NOT NULL
BEGIN
    SELECT RAISE(ABORT, 'Published recipe lines cannot be changed');
END;

CREATE TRIGGER recipe_line_published_no_delete
BEFORE DELETE ON recipe_line
WHEN (SELECT valid_from FROM recipe WHERE id = OLD.recipe_id) IS NOT NULL
BEGIN
    SELECT RAISE(ABORT, 'Published recipe lines cannot be changed');
END;

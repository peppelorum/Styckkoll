ALTER TABLE source_document ADD COLUMN booked INTEGER CHECK (booked IS NULL OR booked IN (0, 1));
DELETE FROM settings WHERE key = 'last_supplier_sync';

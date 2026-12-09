// TASK-030 / SPEC-GRR-LIMITS LIM-028: chạy scripts/grr-limits-audit.sql ở chế độ CHỈ ĐỌC (node:sqlite, Node ≥ 22.5).
// Cách chạy: node scripts/grr-limits-audit.mjs <bản-sao.db>
import { DatabaseSync } from 'node:sqlite';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const file = process.argv[2];
if (!file) { console.error('Cách chạy: node scripts/grr-limits-audit.mjs <bản-sao.db>'); process.exit(2); }
const db = new DatabaseSync(file, { readOnly: true });
const sql = fs.readFileSync(path.join(path.dirname(fileURLToPath(import.meta.url)), 'grr-limits-audit.sql'), 'utf8');
const statements = sql.split(/;\s*(?:\r?\n|$)/).map(s => s.replace(/^\s*--.*$/gm, '').trim()).filter(Boolean);
const migration = db.prepare('SELECT MigrationId FROM "__EFMigrationsHistory" ORDER BY MigrationId DESC LIMIT 1').get();
console.log(`CSDL: ${file}`);
console.log(`Migration cuối: ${migration?.MigrationId ?? '(không có)'}`);
console.log(`Tổng Study: ${db.prepare('SELECT COUNT(*) AS n FROM AnalysisStudies').get().n}; GR&R: ${db.prepare("SELECT COUNT(*) AS n FROM AnalysisStudies WHERE Type = 'Grr'").get().n}`);
statements.forEach((statement, i) => {
  const rows = db.prepare(statement).all();
  console.log(`\n# Truy vấn ${i + 1}: ${rows.length} dòng`);
  for (const row of rows) console.log(JSON.stringify(row));
});
db.close();

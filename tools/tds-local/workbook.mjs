import { readFile, rename } from "node:fs/promises";
import { createRequire } from "node:module";
import { pathToFileURL } from "node:url";

const [input, output] = process.argv.slice(2);
if (!input || !output) throw new Error("Usage: node workbook.mjs sheets.json output.xlsx");
const require = createRequire(import.meta.url);
const { Workbook, SpreadsheetFile } = await import(pathToFileURL(require.resolve("@oai/artifact-tool")));
const records = JSON.parse(await readFile(input, "utf8"));
const workbook = Workbook.create();
const widths = {
  Documents: [50, 23, 55, 28, 18, 21, 25, 22],
  Specifications: [48, 18, 38, 32, 18, 22, 26, 20, 76, 24, 28],
  Review: [48, 52, 26, 20, 85],
  "Đối chiếu tên": [43, 18, 15, 65, 30, 25, 42],
};
let sequence = 0;
for (const [title, rows] of Object.entries(records)) {
  const sheet = workbook.worksheets.add(title);
  const columns = rows[0].length;
  for (let i = 0; i < rows.length; i += 1000) {
    const batch = rows.slice(i, i + 1000).map(row => row.map(value =>
      typeof value === "string" && value.startsWith("=") ? "'" + value : value));
    sheet.getRangeByIndexes(i, 0, batch.length, columns).values = batch;
  }
  const last = String.fromCharCode(64 + columns);
  const table = sheet.tables.add(`A1:${last}${rows.length}`, true, `TdsLocal${++sequence}`);
  table.style = "TableStyleMedium2";
  table.showFilterButton = true;
  sheet.freezePanes.freezeRows(1);
  widths[title].forEach((width, i) => {
    sheet.getRangeByIndexes(0, i, rows.length, 1).format.columnWidth = width;
  });
}
const file = await SpreadsheetFile.exportXlsx(workbook);
const temporary = output + ".tmp";
await file.save(temporary);
await rename(temporary, output);

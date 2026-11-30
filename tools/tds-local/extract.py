"""Offline TDS/SDS inventory and extraction. See README.md for the two CLI steps."""
import argparse
import collections
import csv
import hashlib
import io
import json
import logging
import os
from pathlib import Path
import re
import stat
import unicodedata
from xml.etree import ElementTree
from zipfile import ZipFile

from openpyxl import load_workbook
from pypdf import PdfReader


def fold(s):
    return "".join(c for c in unicodedata.normalize("NFD", s.lower().replace("đ", "d"))
                   if not unicodedata.combining(c))


PROPERTY = re.compile(
    r"^(?:bulk |apparent |relative |specific |melt |mass |tap |pour |notched |unnotched )?"
    r"(?:density|gravity|weight|appearance|colou?r|odor|odour|physical state|form\b|purity|"
    r"volatile|moisture|water content|ash|melting|softening|boiling|flash point|solubility|"
    r"viscosity|flow (?:index|rate)|mfr\b|mfi\b|mvr\b|tensile|flexural|impact|izod|charpy|vicat|"
    r"hardness|elongation|shrinkage|light transmittance|particle size|ph\b|heat deflection|"
    r"ty trong|ti trong|khoi luong rieng|ngoai quan|mau sac|chi so chay|do [a-z]|nhiet do|ham luong)")
NUMBER = re.compile(r"^[<>≤≥~±+\-–(\d.,]")
UNIT = re.compile(r"^(?:%|°[CF]|℃|[mkMGT]?Pa(?:[.·]s)?|kg|mg|g|cm|mm|mL|cm3|g/cm[³3]|"
                  r"kg/m[³3]|g/10\s*(?:min|phút)|k?J/m[²2]?|N/mm[²2]?|µm|μm|ppm|MPa|GPa)$", re.I)
METHOD = re.compile(r"^(?:ASTM|ISO|DIN|JIS|IEC|GB[/ T]|TCVN)\s*[-\w]", re.I)


def field(title):
    t = fold(title).strip().strip(":")
    if re.search(r"test method|phuong phap|^method$|^standard$", t): return "method"
    if re.search(r"^units?$|don vi", t): return "unit"
    if re.search(r"condition|dieu kien", t): return "condition"
    if re.search(r"^(property|properties|item|parameter|characteristic|chi tieu|thuoc tinh|tinh chat)", t): return "name"
    if re.search(r"value|ket qua|typical|gia tri|^result|^specification", t): return "value"
    return ""


def classify(name, text):
    t = fold(text[:6000])
    if re.search(r"\b(?:material )?safety data sheet\b|phieu an toan hoa chat", t): return "SDS", "title"
    if re.search(r"technical (?:data|specification) sheet|bang thong so ky thuat", t): return "TDS", "title"
    if re.search(r"msds|\bsds\b|_sds", name, re.I): return "SDS", "filename"
    if "tds" in name.lower(): return "TDS", "filename"
    return "Unknown", "unconfirmed"


def parse_line(line, headers):
    parts = [s.strip() for s in re.split(r"\t+| {2,}", line.strip()) if s.strip()]
    if len(parts) == 1:
        parts = [s.strip() for s in re.split(r"[:：]", parts[0], maxsplit=1)]
    if len(parts) < 2: return None, headers
    labels = [field(v) for v in parts]
    if "name" in labels and any(v in labels for v in ("method", "unit", "value")):
        return None, labels
    if parts[0].isdigit() and (not headers or len(parts) != len(headers)):
        parts = parts[1:]
    if len(parts) < 2: return None, headers
    name = re.sub(r"^\d+[.)]?\s+", "", parts[0])
    if len(name) > 100 or not PROPERTY.search(fold(name)): return None, headers
    if headers and len(parts) == len(headers) and headers.count("value") == 1 and headers.count("name") == 1 and all(headers):
        row = dict(zip(headers, parts))
        if row["name"] == parts[0] and len(set(headers)) == len(headers):
            return [name, row["value"], row.get("unit",""), row.get("method",""), row.get("condition","")], headers
    tail = parts[1:]
    units = [s for s in tail if UNIT.fullmatch(s)]
    methods = [s for s in tail if METHOD.match(s)]
    values = [s for s in tail if s not in units and s not in methods]
    if len(values) == 1 and len(units) <= 1 and len(methods) <= 1:
        val = values[0]
        if NUMBER.match(val) or re.search(r"appearance|colou?r|odor|odour|physical state|form|ngoai quan|mau sac", fold(name)):
            return [name, val, next(iter(units), ""), next(iter(methods), ""), ""], headers
    return [name, "", "", "", ""], headers


def pages(data, ext):
    stream = io.BytesIO(data)
    if ext == ".pdf":
        pdf = PdfReader(stream, strict=False)
        if pdf.is_encrypted and not pdf.decrypt(""): raise ValueError("encrypted_pdf")
        for n, page in enumerate(pdf.pages, 1):
            yield f"page {n}", page.extract_text(extraction_mode="layout")
    elif ext in (".docx", ".xlsx"):
        with ZipFile(stream) as z:
            if sum(info.file_size for info in z.infolist()) > 80_000_000: raise ValueError("office_size_limit")
            if ext == ".docx":
                doc = ElementTree.fromstring(z.read("word/document.xml"))
                ns = "{http://schemas.openxmlformats.org/wordprocessingml/2006/main}"
                for n, row in enumerate(doc.iter(ns+"tr"), 1):
                    yield f"table row {n}", "\t".join("".join(t.text or "" for t in c.iter(ns+"t")) for c in row.findall(ns+"tc"))
                return
        stream.seek(0)
        book = load_workbook(stream, read_only=True, data_only=True)
        try:
            for sheet in book:
                for n, row in enumerate(sheet.values, 1):
                    yield f"{sheet.title}!{n}", "\t".join(str(x) if x is not None else "" for x in row)
        finally: book.close()
    elif ext in (".txt", ".csv"):
        text = data.decode("utf-8-sig")
        lines = text.splitlines()
        if ext == ".csv": lines = ["\t".join(row) for row in csv.reader(io.StringIO(text))]
        for n, line in enumerate(lines, 1): yield f"line {n}", line
    else:
        raise ValueError("ocr_or_conversion_required")


def extract(data, ext):
    specs, uncertain = [], []
    sample = ""
    has_text = False
    headers = []
    for loc, text in pages(data, ext):
        if ext == ".pdf": headers = []
        sample += text[:max(0, 6000-len(sample))]
        has_text |= bool(text.strip())
        for line in text.splitlines():
            fields, headers = parse_line(line, headers)
            if fields is None: continue
            evidence = line.strip()
            if fields[1]:
                specs.append([*fields, loc, evidence])
            else:
                uncertain.append([loc, evidence])
    return {"title":sample[:6000], "specs":specs, "uncertain":uncertain,
            "status":"local_candidates" if specs else "layout_review" if has_text else "no_text_layer"}


def baseline(path):
    if not path: return {}
    w = load_workbook(path, read_only=True, data_only=True)
    try:
        docs = {r[1]: {"type":r[5], "specs":[], "status":r[2]} for r in list(w["Documents"].values)[1:]
                if r[2] in ("extracted", "excluded")}
        for r in list(w["Specifications"].values)[1:]:
            docs[r[11]]["specs"].append(list(r[2:9]))
        return docs
    finally: w.close()


def write_json(path, data):
    temp = path.with_suffix(".tmp")
    temp.write_text(json.dumps(data, ensure_ascii=False), encoding="utf-8")
    temp.replace(path)


def checked_rows(rec):
    """Separate adjacent key:value pairs and move uncertain prose to review."""
    accepted = []
    uncertain = []
    for loc, evidence in rec["uncertain"]:
        parts = [v.strip() for v in re.split(r" {2,}|\t+", evidence) if v.strip()]
        if len(parts) < 2:
            uncertain.append([loc, evidence])
            continue
        name, *tail = parts
        if len(parts) == 4 and NUMBER.match(parts[1]) and NUMBER.match(parts[3]) and re.match(
            r"^(?:resistance to|fastness to|specific surface|average size|hydrochloric acid resistance|"
            r"bulk density|specific gravity|tensile strength|flexural modulus)\b", parts[2], re.I
        ):
            for k, v in zip(parts[::2], parts[1::2]):
                accepted.append([k, v, "", "", "", loc, evidence])
            continue
        method = tail.pop() if tail and METHOD.match(tail[-1]) else ""
        if len(tail) == 2 and tail[0] in ("<",">","≤","≥","~","±") and NUMBER.match(tail[1]):
            accepted.append([name, " ".join(tail), "", method, "", loc, evidence])
        elif len(tail) == 2 and NUMBER.match(tail[0]) and re.fullmatch(r"\[[^\[\]]{1,14}\]",tail[1]):
            accepted.append([name, tail[0], tail[1], method, "", loc, evidence])
        elif len(tail) == 1 and re.fullmatch(r"(?:not (?:applicable|available|established|determined)|"
                                             r"no (?:data|information)(?: available)?|n/?a)\.?",tail[0],re.I):
            accepted.append([name, tail[0], "", method, "", loc, evidence])
        else:
            uncertain.append([loc, evidence])
    for item in rec["specs"]:
        name, value, unit, method, condition, loc, evidence = item
        if re.match(r"^form\s+(an?|the|of|when|in|on)\b", name, re.I):
            uncertain.append([loc, evidence])
            continue
        if re.search(r"[:：]\s*\S", name):
            # A PDF can print two complete label:value pairs side by side.
            pairs = [re.split(r"[:：]", cell.strip(), maxsplit=1)
                     for cell in re.split(r" {2,}|\t+", evidence) if cell.strip()]
            if all(len(p) == 2 and p[0].strip() and p[1].strip() and ":" not in p[1] for p in pairs):
                for key, val in pairs:
                    if PROPERTY.search(fold(key.strip())):
                        accepted.append([key.strip(),val.strip(),"","","",loc,evidence])
            else:
                uncertain.append([loc,evidence])
            continue
        accepted.append(item)
    return accepted, uncertain


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--config", type=Path, required=True)
    parser.add_argument("--baseline", type=Path)
    parser.add_argument("--work", type=Path, required=True)
    args = parser.parse_args()
    cfg = json.loads(args.config.read_text(encoding="utf-8-sig"))["MaterialDocumentImport"]
    roots = cfg.get("SourceRoots") or [cfg["SourceRoot"]]
    extensions = {ext.lower() for ext in cfg["AllowedExtensions"]}
    prior = baseline(args.baseline)
    cache = args.work/"cache-v1"
    cache.mkdir(parents=True, exist_ok=True)
    docs = [["File","Source folder","Relative path","SHA256","Document type","Type source","Status","Specification rows"]]
    specs = [["File","Document type","Specification","Value / range (original)","Unit","Test method","Conditions","Source location","Evidence (original)","Extraction source","SHA256"]]
    review = [["File","Relative path","Reason","Location","Evidence / detail"]]
    names = collections.defaultdict(list)
    seen = {}
    def fail(e): raise e
    for folder in roots:
        root = Path(folder)
        for parent, dirs, files in os.walk(root, onerror=fail):
            dirs[:] = sorted(d for d in dirs if not (os.stat(Path(parent)/d, follow_symlinks=False).st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT)) if os.name=="nt" else sorted(dirs)
            if not cfg.get("IncludeSubdirectories",True): dirs.clear()
            for name in sorted(files):
                p = Path(parent)/name
                ext = p.suffix.lower()
                if ext not in extensions: continue
                rel = str(p.relative_to(root))
                sha, dtype, source, status = "", "Unknown", "", ""
                before = len(specs)
                try:
                    attrs = p.stat(follow_symlinks=False)
                    if p.is_symlink() or getattr(attrs, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT:
                        raise ValueError("linked_file_skipped")
                    if attrs.st_size > 10*1024*1024: raise ValueError("file_size_limit")
                    data = p.read_bytes()
                    sha = hashlib.sha256(data).hexdigest().upper()
                    if sha in seen:
                        dtype, source = seen[sha]
                        status = "duplicate"
                    else:
                        if sha in prior:
                            rec = prior[sha]
                            dtype, source, status = rec["type"], "previous workbook", rec["status"]
                            extracted = rec["specs"]
                        else:
                            path = cache/(sha+ext+".json")
                            if path.exists(): rec = json.loads(path.read_text(encoding="utf-8"))
                            else:
                                rec = extract(data, ext)
                                write_json(path, rec)
                            dtype, source = classify(name, rec["title"])
                            status = rec["status"]
                            extracted, uncertain = checked_rows(rec)
                            if not extracted and status == "local_candidates": status = "layout_review"
                            for loc, evidence in uncertain:
                                review.append([name,rel,"ambiguous_columns",loc,evidence])
                        for row in extracted:
                            spec = [name,dtype,*row, "previous workbook" if sha in prior else "local – QC review",sha]
                            specs.append(spec)
                            names[row[0] or ""].append((sha,name,row[1]))
                        seen[sha] = (dtype,source)
                except Exception as e:
                    status = str(e) if type(e) is ValueError and str(e) in ("file_size_limit","encrypted_pdf","office_size_limit","ocr_or_conversion_required","linked_file_skipped") else type(e).__name__
                    dtype, source = classify(name,"")
                if status not in ("extracted","local_candidates","duplicate","excluded"):
                    review.append([name,rel,status,"",""])
                docs.append([name,root.name,rel,sha,dtype,source,status,len(specs)-before])
                if len(docs)%200==1: print(f"{len(docs)-1} files",flush=True)
    qc = [["Tên gốc","Số tài liệu","Số dòng","Ví dụ","Tên chuẩn QC chọn","Trạng thái đối chiếu","Ghi chú QC"]]
    for name, group in sorted(names.items()):
        qc.append([name,len({x[0] for x in group}),len(group),f"{group[0][2]} | {group[0][1]}","","",""])
    write_json(args.work/"sheets.json",{"Documents":docs,"Specifications":specs,"Review":review,"Đối chiếu tên":qc})
    print("Documents:",len(docs)-1,"Specifications:",len(specs)-1,flush=True)


if __name__ == "__main__":
    logging.getLogger("pypdf").setLevel(logging.ERROR)
    main()

"""Writes sample SmartBid-style exports for testing Bid Tracker (standard library only).

    python3 make_smartbid_samples.py <folder> [step]

Three files, in the shapes exported bidder lists usually take:
  Harbor Point Bidders.xlsx  - title rows above the headings, a Trade column, Excel date numbers
  Westgate School.csv        - one heading row, project name in a column
  Maple Court.xls            - a web-page "Excel" export with trade group rows and no Trade column
Step 2 changes some responses, so a second sync has changes to find.
"""
import os
import sys
import zipfile
from xml.sax.saxutils import escape

folder = sys.argv[1]
step = int(sys.argv[2]) if len(sys.argv) > 2 else 1
os.makedirs(folder, exist_ok=True)


def col(i):
    s = ""
    i += 1
    while i:
        i, r = divmod(i - 1, 26)
        s = chr(65 + r) + s
    return s


def write_xlsx(path, rows):
    strings, index = [], {}
    sheet_rows = []
    for r, row in enumerate(rows, 1):
        cells = []
        for c, v in enumerate(row):
            if v is None or v == "":
                continue
            ref = "%s%d" % (col(c), r)
            if isinstance(v, (int, float)):
                cells.append('<c r="%s"><v>%s</v></c>' % (ref, v))
            else:
                if v not in index:
                    index[v] = len(strings)
                    strings.append(v)
                cells.append('<c r="%s" t="s"><v>%d</v></c>' % (ref, index[v]))
        sheet_rows.append('<row r="%d">%s</row>' % (r, "".join(cells)))
    ns = 'xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"'
    rel = 'xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"'
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as z:
        z.writestr("[Content_Types].xml",
                   '<?xml version="1.0" encoding="UTF-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">'
                   '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>'
                   '<Default Extension="xml" ContentType="application/xml"/>'
                   '<Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>'
                   '<Override PartName="/xl/worksheets/data.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>'
                   '<Override PartName="/xl/sharedStrings.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml"/>'
                   '</Types>')
        z.writestr("_rels/.rels",
                   '<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'
                   '<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>'
                   '</Relationships>')
        # The sheet is deliberately not named sheet1.xml, to check the tracker follows the workbook's links.
        z.writestr("xl/workbook.xml", '<?xml version="1.0" encoding="UTF-8"?><workbook %s %s><sheets>'
                   '<sheet name="Bidders" sheetId="1" r:id="rId7"/></sheets></workbook>' % (ns, rel))
        z.writestr("xl/_rels/workbook.xml.rels",
                   '<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'
                   '<Relationship Id="rId7" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/data.xml"/>'
                   '<Relationship Id="rId8" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings" Target="sharedStrings.xml"/>'
                   '</Relationships>')
        z.writestr("xl/worksheets/data.xml", '<?xml version="1.0" encoding="UTF-8"?><worksheet %s><sheetData>%s</sheetData></worksheet>'
                   % (ns, "".join(sheet_rows)))
        z.writestr("xl/sharedStrings.xml", '<?xml version="1.0" encoding="UTF-8"?><sst %s count="%d" uniqueCount="%d">%s</sst>'
                   % (ns, len(strings), len(strings), "".join("<si><t>%s</t></si>" % escape(s) for s in strings)))


# 1. Excel export with title rows. 47500.5 = an Excel date number (2030-01-18 12:00).
harbor = [
    ["Harbor Point Office - All Bidders List"],
    ["Bid Date: 01/20/2030 2:00 PM"],
    [],
    ["Trade", "Company", "Contact", "Email", "Phone", "Response", "Last Viewed", "Bid Amount"],
    ["03 - Concrete", "Solid Ground Concrete", "Mia Fox", "mia@solidground.test", "206-555-0110", "Will Bid", 47500.5, ""],
    ["03 - Concrete", "Rock Steady Inc", "Dan Cole", "dan@rocksteady.test", "", "Undecided", "", ""],
    ["03 - Concrete", "Rock Steady Inc", "Eve Cole", "eve@rocksteady.test", "", "", "", ""],
    ["09 - Drywall", "Wallflower Drywall", "Ivy Tran", "ivy@wallflower.test", "", "Not Bidding", 47498, ""],
    ["09 - Drywall", "Smooth Finish LLC", "Gus Hale", "gus@smooth.test", "", "", "", ""],
]
if step >= 2:
    harbor[8][5] = "Bid Submitted"; harbor[8][7] = "$88,250.00"   # Smooth Finish submits a bid
    harbor[5][5] = "Will Not Bid"                                 # Rock Steady declines
write_xlsx(os.path.join(folder, "Harbor Point Bidders.xlsx"), harbor)

# 2. CSV with the project in a column.
status = "Viewed" if step == 1 else "Bidding"
with open(os.path.join(folder, "Westgate School.csv"), "w", encoding="utf-8-sig", newline="") as f:
    f.write('Project,Bid Package,Bidder,Contact,Email,Status,Bid Date\r\n')
    f.write('Westgate School,Roofing,"Top Hat Roofing, Inc.",Ray Moss,ray@tophat.test,%s,2030-03-03\r\n' % status)
    f.write('Westgate School,Roofing,Sky High Roofs,Lu Wen,lu@skyhigh.test,Invited,2030-03-03\r\n')

# 3. A web page saved with an .xls name, trades as group rows.
maple_resp = "Declined" if step == 1 else "Declined"
html = """<html><body><table>
<tr><td colspan="4"><b>Maple Court Apartments</b></td></tr>
<tr><th>Bidder</th><th>Contact</th><th>E-mail</th><th>Bid Response</th></tr>
<tr><td colspan="4">Electrical</td></tr>
<tr><td>Amp &amp; Ohm</td><td>Rae Sun</td><td>rae@ampohm.test</td><td>Bidding</td></tr>
<tr><td>Live Wire LLC</td><td>Tom Hu</td><td>tom@livewire.test</td><td>%s</td></tr>
<tr><td colspan="4">Painting</td></tr>
<tr><td>Fresh Coat</td><td>Liz Oh</td><td>liz@freshcoat.test</td><td>No Response</td></tr>
</table></body></html>""" % maple_resp
with open(os.path.join(folder, "Maple Court.xls"), "w", encoding="utf-8") as f:
    f.write(html)

# Files the tracker should skip without failing the sync.
open(os.path.join(folder, "~$Harbor Point Bidders.xlsx"), "wb").write(b"lock")
open(os.path.join(folder, "notes.txt"), "w").write("not an export")

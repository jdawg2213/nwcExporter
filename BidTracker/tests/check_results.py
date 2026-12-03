"""Checks the files a test run of Bid Tracker wrote (see run-tests.sh)."""
import json
import os
import sys

root = sys.argv[1]
data_dir = os.path.join(root, "local", "BidTracker", "data")
out = os.path.join(root, "out")
failures = []


def check(cond, what):
    print(("PASS " if cond else "FAIL ") + what)
    if not cond:
        failures.append(what)


def load(path):
    with open(path, encoding="utf-8-sig") as f:
        return json.load(f)


first = load(os.path.join(root, "latest-1.json"))
latest = load(os.path.join(data_dir, "latest.json"))


def item(d, bidder):
    found = [i for i in d["items"] if i["Bidder"] == bidder]
    return found[0] if found else {}


# ---- first sync: everything read, saved as the starting point
check(first["first_run"] is True, "first sync is marked as the starting point")
check(len(first["history"]) == 0, "first sync records no changes")
check(len(first["projects"]) == 5, "5 projects (2 BuildingConnected + 3 SmartBid), got %d" % len(first["projects"]))
check(len(first["packages"]) == 8, "8 bid packages, got %d" % len(first["packages"]))
check(len(first["items"]) == 15, "15 bidders, got %d" % len(first["items"]))
check(not any("Old Library" in p["name"] for p in first["projects"]), "unselected project is not read")
check(item(first, "Pipe Dreams Plumbing").get("Response") == "Bid submitted", "BC: bidder with a bid shows Bid submitted")
check(item(first, "Pipe Dreams Plumbing").get("Bid Amount") == "182500", "BC: bid total read")
check(item(first, "Volt Bros").get("Response") == "Viewed", "BC: VIEWED -> Viewed")
check(item(first, "Volt Bros").get("Last Viewed", "").startswith("2029-12-0"), "BC: last viewed date read")
check(item(first, "Circuit Co").get("Response") == "Declined", "BC: DECLINED -> Declined")
check(item(first, "Timber Works").get("Contact") == "Pat Moe; Al Moe", "BC: all invitees listed as contacts")
check(item(first, "Bright Spark Electric").get("Phone") == "503-555-0101", "BC: phone read")
check(item(first, "Bright Spark Electric").get("Bid Package") == "26 Electrical", "BC: bid package number and name")
check("/projects/p1/bid-packages/bp1" in item(first, "Bright Spark Electric").get("Link", ""), "BC: link to the bid package")
elec = [p for p in first["packages"] if p["Package Key"] == "bc:p1:bp1"][0]
check((elec["Invited"], elec["Viewed"], elec["Declined"], elec["No Response"]) == (3, 1, 1, 1), "BC: package counts %s" % elec)

h = item(first, "Solid Ground Concrete")
check(h.get("Project") == "Harbor Point Office", "SmartBid xlsx: project name from the title row, got %r" % h.get("Project"))
check(h.get("Bid Package") == "03 - Concrete", "SmartBid xlsx: trade column")
check(h.get("Response") == "Bidding", "SmartBid xlsx: 'Will Bid' -> Bidding")
check(h.get("Bids Due", "").startswith("2030-01-20T14:00"), "SmartBid xlsx: bid date from the title rows, got %r" % h.get("Bids Due"))
check(h.get("Last Viewed", "").startswith("2030-01-"), "SmartBid xlsx: Excel date number converted, got %r" % h.get("Last Viewed"))
check(item(first, "Rock Steady Inc").get("Contact") == "Dan Cole; Eve Cole", "SmartBid xlsx: two contacts of one company merged")
check(item(first, "Rock Steady Inc").get("Response") == "Undecided", "SmartBid xlsx: merged company keeps its response")
check(item(first, "Wallflower Drywall").get("Response") == "Declined", "SmartBid xlsx: 'Not Bidding' -> Declined")
t = item(first, "Top Hat Roofing, Inc.")
check(t.get("Project") == "Westgate School" and t.get("Bid Package") == "Roofing", "SmartBid csv: project and package columns")
check(t.get("Bids Due") == "2030-03-03", "SmartBid csv: bid date")
a = item(first, "Amp & Ohm")
check(a.get("Project") == "Maple Court Apartments" and a.get("Bid Package") == "Electrical", "SmartBid html .xls: title and group rows, got %r" % a)
check(item(first, "Fresh Coat").get("Bid Package") == "Painting", "SmartBid html .xls: second group row")
check(item(first, "Fresh Coat").get("Response") == "No response", "SmartBid: 'No Response' -> No response")
check(not first["warnings"], "no warnings on the first sync: %s" % first["warnings"])

# ---- second sync: the changes are found
check(latest["first_run"] is False, "second sync is not a first run")
ev = latest["history"]


def has(change, bidder=None, contains=None, package=None):
    for e in ev:
        if e["Change"] != change:
            continue
        if bidder and e["Bidder"] != bidder:
            continue
        if package and e["Bid Package"] != package:
            continue
        if contains and contains not in e["Changed Fields"]:
            continue
        return True
    return False


check(has("Updated", "Bright Spark Electric", "Response: No response -> Bidding"), "BC: response change found")
check(has("Updated", "Volt Bros", "Response: Viewed -> Declined"), "BC: decline found")
check(has("Updated", "Flow Masters", "Bid Amount: - -> 162000.5"), "BC: new bid with line items found")
check(has("New", "Nail It Framing"), "BC: newly invited bidder found")
check(has("Removed", "Circuit Co"), "BC: removed bidder found")
check(has("Updated", package="Framing", contains="Bids Due"), "BC: bid date change found")
check(has("Updated", "Smooth Finish LLC", "Bid Amount: - -> 88250"), "SmartBid: bid found")
check(has("Updated", "Rock Steady Inc", "Response: Undecided -> Declined"), "SmartBid: decline found")
check(has("Updated", "Top Hat Roofing, Inc.", "Response: Viewed -> Bidding"), "SmartBid csv: response change found")
check(not any(e["Project"].startswith("Maple") for e in ev), "unchanged project has no changes")
check(len(ev) == 9, "9 changes in all, got %d: %s" % (len(ev), [(e["Change"], e["Bidder"], e["Changed Fields"]) for e in ev]))
check(item(latest, "Flow Masters").get("Change") == "Updated", "Change column filled in")

# ---- files
for f in ["All Bidders.csv", "All Bid Packages.csv", "Dashboard.html", os.path.join("Changes", "Change History.csv"),
          os.path.join("Projects", "24-101 Riverside Clinic", "Bidders.csv")]:
    check(os.path.exists(os.path.join(out, f)), "wrote " + f)
html = open(os.path.join(out, "Dashboard.html"), encoding="utf-8").read()
check("/*__EMBEDDED_DATA__*/null" not in html and "Riverside Clinic" in html, "dashboard has the data embedded")
check(os.path.exists(os.path.join(data_dir, "bc-sample.json")), "saved a sample of BuildingConnected's fields")

print()
print("%d failed" % len(failures) if failures else "All checks passed.")
sys.exit(1 if failures else 0)

using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Net;
using System.Web.Mvc;
using Juvenile_Record_System.Helpers;
using Juvenile_Record_System.Models;

public class JuvenilesController : Controller
{
    private JuvenileContext db = new JuvenileContext();

    // GET: Juveniles (List & Search matching GUI specs)
    public ActionResult Index(string searchString, int? id = null, int? violationId = null)
    {
        var juveniles = db.Juveniles.AsQueryable();

        if (!String.IsNullOrEmpty(searchString))
        {
            juveniles = juveniles.Where(j => j.FullName.Contains(searchString) || j.JuvenileId.ToString().Contains(searchString));
        }

        LoadReviewOfficerLogs(id, violationId);
        return View("~/Views/Enforcement/Juveniles.cshtml", juveniles.ToList());
    }

    // GET: Juveniles/Create (Register new juvenile profile)
    public ActionResult Create()
    {
        return View();
    }

    // POST: Juveniles/Create
    [HttpPost]
    [ValidateAntiForgeryToken]
    public ActionResult Create([Bind(Include = "FullName,BirthDate,Address")] Juvenile juvenile, string guardianName, string relationship, string contactNo)
    {
        if (ModelState.IsValid)
        {
            // Set default creation audit metadata (e.g., created by logged-in user ID 1 for now)
            juvenile.CreatedBy = 1;
            juvenile.CreatedAt = DateTime.Now;
            juvenile.RecordStatus = "Active";

            db.Juveniles.Add(juvenile);
            db.SaveChanges();

            // Save Guardian details linked to this juvenile
            if (!String.IsNullOrEmpty(guardianName))
            {
                Guardian guardian = new Guardian
                {
                    JuvenileId = juvenile.JuvenileId,
                    FullName = guardianName,
                    Relationship = relationship,
                    ContactNo = contactNo
                };
                db.Guardians.Add(guardian);
                db.SaveChanges();
            }

            return RedirectToAction("Index");
        }

        return View(juvenile);
    }

    // GET: Juveniles/Edit/5 (Update existing profile)
    public ActionResult Edit(int? id)
    {
        if (id == null)
        {
            return new HttpStatusCodeResult(HttpStatusCode.BadRequest);
        }
        Juvenile juvenile = db.Juveniles.Find(id);
        if (juvenile == null)
        {
            return HttpNotFound();
        }
        return View(juvenile);
    }

    // POST: Juveniles/Edit/5
    [HttpPost]
    [ValidateAntiForgeryToken]
    public ActionResult Edit([Bind(Include = "JuvenileId,FullName,BirthDate,Address,RecordStatus,CreatedBy,CreatedAt")] Juvenile juvenile)
    {
        if (ModelState.IsValid)
        {
            juvenile.UpdatedAt = DateTime.Now;
            juvenile.UpdatedBy = 1; // Current user ID placeholder
            db.Entry(juvenile).State = EntityState.Modified;
            db.SaveChanges();
            return RedirectToAction("Index");
        }
        return View(juvenile);
    }

    // ADDED: POST: Juveniles/LogPenalty (Log processed penalty + Review Officer trail)
    [HttpPost]
    [ValidateAntiForgeryToken]
    [AuthorizeRole("Review Officer", "Admin")]
    public ActionResult LogPenalty(int juvenileId, int? violationId, string penaltyDecision, string penaltyRemarks, string recordStatus)
    {
        if (juvenileId <= 0 || string.IsNullOrWhiteSpace(penaltyDecision))
        {
            TempData["ErrorMessage"] = "Please select a juvenile and enter a processed penalty.";
            return RedirectToAction("Index");
        }

        if (Session["UserId"] == null || !int.TryParse(Session["UserId"].ToString(), out int officerId) || officerId <= 0)
        {
            return RedirectToAction("Login", "Authentication");
        }

        Juvenile juvenile = db.Juveniles.Find(juvenileId);
        if (juvenile == null)
        {
            return HttpNotFound();
        }

        Violation violation = (violationId.HasValue && violationId.Value > 0)
            ? db.Violations.FirstOrDefault(v => v.ViolationId == violationId.Value && v.JuvenileId == juvenileId)
            : null;

        DateTime now = DateTime.Now;
        string cleanPenalty = penaltyDecision.Trim();
        string cleanRemarks = string.IsNullOrWhiteSpace(penaltyRemarks) ? "None" : penaltyRemarks.Trim();

        if (violation != null)
        {
            violation.Status = "Penalty Logged";
            string note = $"[Penalty Logged ({now:yyyy-MM-dd HH:mm}): {cleanPenalty} | Remarks: {cleanRemarks}]";
            violation.Description = string.IsNullOrWhiteSpace(violation.Description)
                ? note
                : $"{violation.Description}\n{note}";
        }

        if (!string.IsNullOrWhiteSpace(recordStatus))
        {
            juvenile.RecordStatus = recordStatus.Trim();
        }
        juvenile.UpdatedBy = officerId;
        juvenile.UpdatedAt = now;

        db.AuditLogs.Add(new AuditLog
        {
            UserId = officerId,
            Action = "Log Processed Penalty",
            EntityType = violation != null ? "Violation" : "Juvenile",
            EntityId = violation != null ? violation.ViolationId.ToString() : juvenile.JuvenileId.ToString(),
            Details = $"J-{juvenile.JuvenileId:D5} ({juvenile.FullName}) | Penalty: {cleanPenalty} | Remarks: {cleanRemarks}",
            CreatedAt = now
        });

        db.SaveChanges();

        TempData["SuccessMessage"] = $"Penalty logged for J-{juvenile.JuvenileId:D5} ({juvenile.FullName}).";
        return RedirectToAction("Index", new { id = juvenile.JuvenileId, violationId = violationId });
    }

    // ADDED: Load historical records, violation logs, and audit trails for Review Officer
    public void LoadReviewOfficerLogs(int? juvenileId, int? violationId = null)
    {
        var selectedJuvenile = juvenileId.HasValue
            ? db.Juveniles.AsNoTracking().FirstOrDefault(j => j.JuvenileId == juvenileId.Value)
            : db.Juveniles.AsNoTracking().OrderBy(j => j.FullName).FirstOrDefault();

        var violations = selectedJuvenile != null
            ? db.Violations
                .AsNoTracking()
                .Include(v => v.Recorder)
                .Where(v => v.JuvenileId == selectedJuvenile.JuvenileId)
                .OrderByDescending(v => v.ViolationDate)
                .ThenByDescending(v => v.ViolationId)
                .ToList()
            : new List<Violation>();

        var historicalRecords = violations
            .Where(v => string.Equals(v.Status, "Penalty Logged", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(v.Status, "Processed", StringComparison.OrdinalIgnoreCase))
            .ToList();

        List<AuditLog> auditLogs;
        if (selectedJuvenile != null)
        {
            var violationIds = violations.Select(v => v.ViolationId.ToString()).ToList();
            string jIdStr = selectedJuvenile.JuvenileId.ToString();
            string jCode = $"J-{selectedJuvenile.JuvenileId:D5}";

            auditLogs = db.AuditLogs
                .AsNoTracking()
                .Include(a => a.User)
                .Where(a =>
                    (a.EntityType == "Juvenile" && a.EntityId == jIdStr) ||
                    (a.EntityType == "Violation" && violationIds.Contains(a.EntityId)) ||
                    (a.Details != null && a.Details.Contains(jCode)))
                .OrderByDescending(a => a.CreatedAt)
                .ThenByDescending(a => a.AuditId)
                .ToList();
        }
        else
        {
            auditLogs = new List<AuditLog>();
        }

        ViewBag.SelectedJuvenile = selectedJuvenile;
        ViewBag.SelectedViolationId = violationId;
        ViewBag.Violations = violations;
        ViewBag.HistoricalRecords = historicalRecords;
        ViewBag.AuditLogs = auditLogs;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            db.Dispose();
        }
        base.Dispose(disposing);
    }
}
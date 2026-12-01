using Microsoft.AspNetCore.Mvc;

namespace BoldReports.Convertor.CrystalReportToSSRS.Web.Controllers;

/// <summary>The page.</summary>
public sealed class HomeController : Controller
{
    /// <summary>Shows the upload form and the job status area.</summary>
    /// <returns>The page.</returns>
    [HttpGet("/")]
    public IActionResult Index() => View();

    /// <summary>Shows a short error page without details.</summary>
    /// <returns>A 500 response.</returns>
    [HttpGet("/error")]
    public IActionResult Error() => Problem("The page could not handle the request.");
}

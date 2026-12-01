using BoldReports.Convertor.CrystalReportToSSRS.Web;
using Microsoft.AspNetCore.Http.Features;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<ConverterOptions>(builder.Configuration.GetSection(ConverterOptions.Section));
builder.Services.Configure<JobsOptions>(builder.Configuration.GetSection(JobsOptions.Section));
builder.Services.Configure<UploadOptions>(builder.Configuration.GetSection(UploadOptions.Section));

var maxRequestBytes = builder.Configuration.GetSection(UploadOptions.Section).Get<UploadOptions>()?.MaxRequestBytes
    ?? new UploadOptions().MaxRequestBytes;
builder.Services.Configure<FormOptions>(options => options.MultipartBodyLengthLimit = maxRequestBytes);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = maxRequestBytes);

builder.Services.AddSingleton<JobStore>();
builder.Services.AddSingleton<ConverterRunner>();
builder.Services.AddControllersWithViews();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error");
}

app.UseStaticFiles();
app.UseRouting();
app.MapControllers();

await app.RunAsync().ConfigureAwait(false);

/// <summary>The page's entry point (public for the tests' WebApplicationFactory).</summary>
public partial class Program
{
}

using TaskTracker.Web.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var dataPath = Path.Combine(builder.Environment.ContentRootPath, "Data");
builder.Services.AddSingleton(new ProcessEngineService(dataPath));

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseStaticFiles();
app.UseAntiforgery();

app.MapRazorComponents<TaskTracker.Web.Components.App>()
    .AddInteractiveServerRenderMode();

app.Run();

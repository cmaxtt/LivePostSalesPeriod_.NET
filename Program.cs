using LivePostSalesWorker.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace LivePostSalesWorker;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        var host = Host.CreateDefaultBuilder(args)
            .ConfigureServices((context, services) =>
            {
                services.Configure<SyncSettings>(context.Configuration.GetSection("SyncSettings"));
                services.AddSingleton<ISyncRepository, SyncRepository>();
                services.AddScoped<MainForm>(); // Inject MainForm
            })
            .Build();

        // Ensure proper object disposal on app exit
        using (var serviceScope = host.Services.CreateScope())
        {
            var services = serviceScope.ServiceProvider;
            try
            {
                var mainForm = services.GetRequiredService<MainForm>();
                Application.Run(mainForm);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Application Startup Failed: {ex.Message}", "Fatal Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}

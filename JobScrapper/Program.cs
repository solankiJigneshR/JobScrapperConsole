using JobScrapper.Models;
using System;
using System.Threading.Tasks;

class Program
{
    static async Task Main(string[] args)
    {
        Console.WriteLine("Job Scraper Console");
        Console.WriteLine("--------------------");

        // TODO: yaha apna PostgreSQL connection string daal
        //var connectionString = "Host=localhost;Port=5432;Database=JobScrap;Username=postgres;Password=JRSwfh@1993"; Local db

        var connectionString = "Host=ep-odd-bush-a4zl62z0-pooler.us-east-1.aws.neon.tech; Database=NaukriZen; Username=neondb_owner; Password=npg_DlT9Izbg4NHx; SSL Mode=VerifyFull; Channel Binding=Require;"; //Server db

        var scraper = new JobScraper(connectionString);

        await scraper.RunAsync();

        Console.WriteLine("Press any key to exit...");
        Console.ReadKey();
    }
}

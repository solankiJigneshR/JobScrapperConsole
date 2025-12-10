using Dapper;
using HtmlAgilityPack;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel.Syndication;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml;

namespace JobScrapper.Models
{
    public class JobScraper
    {
        private readonly string _connectionString;
        private readonly HttpClient _httpClient;

        public JobScraper(string connectionString)
        {
            _connectionString = connectionString;
            _httpClient = new HttpClient();
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (JobScraperBot/1.0)");
            _httpClient.Timeout = TimeSpan.FromSeconds(30);
        }

        public async Task RunAsync()
        {
            Console.WriteLine("Starting job scraping...");

            var sources = await GetJobSourcesAsync();

            foreach (var source in sources)
            {
                Console.WriteLine($"\n=== Processing: {source.Name} ({source.SourceType}) ===");

                try
                {
                    switch (source.SourceType.ToLower())
                    {
                        case "api":
                            await ProcessApiSource(source);
                            break;

                        case "rss":
                            if (source.ListUrl.Contains("himalayas.app"))
                            {
                                await ProcessHimalayasRss(source);
                            }
                            else
                            {
                                await ProcessRssSource(source);
                            }                            
                            break;

                        case "html":
                            await ProcessHtmlSource(source);
                            break;

                        default:
                            Console.WriteLine($"Unknown source type: {source.SourceType}");
                            break;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Error in {source.Name}: {ex.Message}");
                }

                // little delay to be safe
                await Task.Delay(2000);
            }

            Console.WriteLine("\nScraping finished.");
        }

        private async Task<List<JobSource>> GetJobSourcesAsync()
        {
            using var conn = new NpgsqlConnection(_connectionString);

            var sql = @"SELECT id, name, list_url AS ListUrl, source_type AS SourceType
                    FROM job_sources
                    WHERE is_enabled = TRUE";

            var list = (await conn.QueryAsync<JobSource>(sql)).AsList();

            return list;
        }

        // --------- API source (example: Remotive) ----------
        private async Task ProcessApiSource(JobSource source)
        {
            Console.WriteLine($"Fetching API: {source.ListUrl}");

            var json = await _httpClient.GetStringAsync(source.ListUrl);

            using var doc = JsonDocument.Parse(json);

            if (!doc.RootElement.TryGetProperty("jobs", out var jobsElement))
            {
                Console.WriteLine("API JSON doesn't contain 'jobs' property. Adjust parsing logic.");
                return;
            }

            int count = 0;

            foreach (var j in jobsElement.EnumerateArray().Take(100)) // latest 1 page approx
            {
                var title = j.GetProperty("title").GetString();
                var company = j.GetProperty("company_name").GetString();
                var applyUrl = j.GetProperty("url").GetString();
                var description = j.GetProperty("description").GetString() ?? "";
                var location = j.GetProperty("candidate_required_location").GetString();
                DateTime? postedDate = null;

                if (j.TryGetProperty("publication_date", out var pubDateProp))
                {
                    if (DateTime.TryParse(pubDateProp.GetString(), out var dt))
                        postedDate = dt.ToUniversalTime();
                }

                var shortDesc = description.Length > 200 ? description[..200] : description;

                var job = new JobDto
                {
                    JobTitle = title,
                    ShortDescription = shortDesc,
                    Company = company,
                    Location = string.IsNullOrWhiteSpace(location) ? "Remote" : location,
                    Salary = null,
                    JobType = "Remote",
                    Category = null,
                    ExperienceLevel = null,
                    ApplyUrl = applyUrl,
                    SourceSite = new Uri(source.ListUrl).Host,
                    SourceJobId = j.TryGetProperty("id", out var idProp) ? idProp.ToString() : null,
                    PostedDate = postedDate ?? DateTime.UtcNow
                };

                var id = await InsertJobUsingSpAsync(job);

                if (id != null)
                {
                    count++;
                    Console.WriteLine($"Inserted [API]: {job.JobTitle}");
                }
                else
                {
                    Console.WriteLine($"Duplicate (skipped): {job.JobTitle}");
                }
            }

            Console.WriteLine($"API done. New jobs inserted: {count}");
        }

        // --------- RSS source -----------
        private async Task ProcessRssSource(JobSource source)
        {
            Console.WriteLine($"Fetching RSS: {source.ListUrl}");

            var xml = await _httpClient.GetStringAsync(source.ListUrl);

            // FIX: Allow unknown namespaces
            var settings = new XmlReaderSettings
            {
                IgnoreComments = true,
                IgnoreWhitespace = true,
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null
            };

            using var stringReader = new StringReader(xml);
            using var reader = XmlReader.Create(stringReader, settings);

            SyndicationFeed feed;

            try
            {
                feed = SyndicationFeed.Load(reader);
            }
            catch (XmlException ex)
            {
                Console.WriteLine($"RSS parse error: {ex.Message}");
                return;
            }

            int count = 0;

            foreach (var item in feed.Items.Take(100))
            {
                var title = item.Title?.Text?.Trim();
                var desc = item.Summary?.Text ?? "";

                var shortDesc = desc.Length > 200 ? desc[..200] : desc;
                var applyUrl = item.Links.FirstOrDefault()?.Uri?.ToString();

                var postedDate = item.PublishDate != DateTimeOffset.MinValue
                    ? item.PublishDate.UtcDateTime
                    : DateTime.UtcNow;

                if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(applyUrl))
                    continue;

                var job = new JobDto
                {
                    JobTitle = title,
                    ShortDescription = shortDesc,
                    Company = null,
                    Location = "Remote",
                    Salary = null,
                    JobType = "Remote",
                    Category = null,
                    ExperienceLevel = null,
                    ApplyUrl = applyUrl,
                    SourceSite = new Uri(source.ListUrl).Host,
                    SourceJobId = null,
                    PostedDate = postedDate
                };

                var id = await InsertJobUsingSpAsync(job);

                if (id != null)
                {
                    count++;
                    Console.WriteLine($"Inserted [RSS]: {job.JobTitle}");
                }
                else
                {
                    Console.WriteLine($"Duplicate (skipped): {job.JobTitle}");
                }
            }

            Console.WriteLine($"RSS done. New jobs inserted: {count}");
        }

        // --------- RSS source for Himalayas site -----------
        private async Task ProcessHimalayasRss(JobSource source)
        {
            Console.WriteLine($"Fetching Himalayas RSS (safe mode): {source.ListUrl}");

            string xml;

            try
            {
                xml = await _httpClient.GetStringAsync(source.ListUrl);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error loading Himalayas RSS: {ex.Message}");
                return;
            }

            // -------- Extract per-item XML blocks --------
            var matches = Regex.Matches(xml, @"<item>([\s\S]*?)</item>", RegexOptions.IgnoreCase);

            if (matches.Count == 0)
            {
                Console.WriteLine("No items found in Himalayas RSS.");
                return;
            }

            int count = 0;

            foreach (Match match in matches)
            {
                string block = match.Groups[1].Value;

                string title = ExtractTag(block, "title");
                string link = ExtractTag(block, "link");
                string description = ExtractTag(block, "description");
                string pubDate = ExtractTag(block, "pubDate");
                string company = ExtractTag(block, "himalayasJobs:companyName");  // Custom tag supported

                if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(link))
                    continue;

                DateTime postedDate = DateTime.UtcNow;
                if (!string.IsNullOrWhiteSpace(pubDate))
                    DateTime.TryParse(pubDate, out postedDate);

                var job = new JobDto
                {
                    JobTitle = title.Trim(),
                    ShortDescription = CleanHtmlProperly(description ?? "", 200),
                    Company = company,
                    Location = "Remote",
                    JobType = "Remote",
                    ApplyUrl = link.Trim(),
                    SourceSite = new Uri(source.ListUrl).Host,
                    SourceJobId = null,
                    PostedDate = postedDate
                };

                var id = await InsertJobUsingSpAsync(job);

                if (id != null)
                {
                    count++;
                    Console.WriteLine($"Inserted [Himalayas]: {job.JobTitle}");
                }
                else
                {
                    Console.WriteLine($"Duplicate skipped: {job.JobTitle}");
                }
            }

            Console.WriteLine($"Himalayas RSS done. Inserted: {count}");
        }




        // --------- HTML source (needs custom selectors per site) -----------
        private async Task ProcessHtmlSource(JobSource source)
        {
            Console.WriteLine($"Fetching HTML: {source.ListUrl}");

            var html = await _httpClient.GetStringAsync(source.ListUrl);

            var doc = new HtmlDocument();
            doc.LoadHtml(html);

            // TODO: yaha har website ke hisaab se selector change karega
            // Example generic:
            var jobNodes = doc.DocumentNode.SelectNodes("//div[contains(@class,'job')]");
            if (jobNodes == null)
            {
                Console.WriteLine("No job nodes found. HTML selectors need adjustment.");
                return;
            }

            int count = 0;

            foreach (var node in jobNodes.Take(100))
            {
                var titleNode = node.SelectSingleNode(".//h2") ?? node.SelectSingleNode(".//h3");
                var descNode = node.SelectSingleNode(".//p");
                var linkNode = node.SelectSingleNode(".//a");

                var title = titleNode?.InnerText?.Trim();
                var desc = descNode?.InnerText?.Trim() ?? "";
                var href = linkNode?.GetAttributeValue("href", null);

                if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(href))
                    continue;

                string applyUrl;
                try
                {
                    // relative link ko absolute banane ke liye
                    applyUrl = new Uri(new Uri(source.ListUrl), href).ToString();
                }
                catch
                {
                    applyUrl = href;
                }

                var shortDesc = desc.Length > 200 ? desc[..200] : desc;

                var job = new JobDto
                {
                    JobTitle = title,
                    ShortDescription = shortDesc,
                    Company = null,
                    Location = "Remote",
                    Salary = null,
                    JobType = "Remote",
                    Category = null,
                    ExperienceLevel = null,
                    ApplyUrl = applyUrl,
                    SourceSite = new Uri(source.ListUrl).Host,
                    SourceJobId = null,
                    PostedDate = DateTime.UtcNow
                };

                var id = await InsertJobUsingSpAsync(job);

                if (id != null)
                {
                    count++;
                    Console.WriteLine($"Inserted [HTML]: {job.JobTitle}");
                }
                else
                {
                    Console.WriteLine($"Duplicate (skipped): {job.JobTitle}");
                }
            }

            Console.WriteLine($"HTML done. New jobs inserted: {count}");
        }

        // --------- Dapper + SP call ----------
        private async Task<Guid?> InsertJobUsingSpAsync(JobDto job)
        {
            if (!string.IsNullOrEmpty(job.ShortDescription))
            {
                job.ShortDescription = CleanHtmlProperly((string)job.ShortDescription, 200);
            }            

            using var conn = new NpgsqlConnection(_connectionString);

            var sql = @"
            SELECT insert_job_if_new(
                @JobTitle,
                @ShortDescription,
                @Company,
                @Location,
                @Salary,
                @JobType,
                @Category,
                @ExperienceLevel,
                @ApplyUrl,
                @SourceSite,
                @SourceJobId,
                @PostedDate
            );
        ";

            var result = await conn.ExecuteScalarAsync<Guid?>(sql, new
            {
                job.JobTitle,
                job.ShortDescription,
                job.Company,
                job.Location,
                job.Salary,
                job.JobType,
                job.Category,
                job.ExperienceLevel,
                job.ApplyUrl,
                job.SourceSite,
                job.SourceJobId,
                job.PostedDate
            });

            return result;  // null -> duplicate
        }

        private string CleanHtmlProperly(string html, int maxLength = 200)
        {
            if (string.IsNullOrWhiteSpace(html))
                return "";

            var doc = new HtmlDocument();
            doc.LoadHtml(html);

            // only inner text, not tags
            var text = HtmlEntity.DeEntitize(doc.DocumentNode.InnerText);

            // remove extra extra spaces
            text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();

            if (text.Length > maxLength)
                text = text.Substring(0, maxLength) + "...";

            return text;
        }

        private string ExtractTag(string block, string tag)
        {
            var match = Regex.Match(block, $@"<{tag}>([\s\S]*?)</{tag}>", RegexOptions.IgnoreCase);

            if (!match.Success)
                return null;

            string value = match.Groups[1].Value.Trim();

            // Remove CDATA wrappers if present
            if (value.StartsWith("<![CDATA["))
            {
                value = value.Replace("<![CDATA[", "").Replace("]]>", "");
            }

            if (value.StartsWith("<![CDATA[", StringComparison.OrdinalIgnoreCase))
            {
                value = value.Substring(9);                 // remove starting <![CDATA[
                value = value.TrimEnd(']', '>');            // remove ending ]]>
            }

            return value.Trim();
        }


    }
}

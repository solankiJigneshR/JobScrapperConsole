using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace JobScrapper.Models
{
    public class JobSource
    {
        public Guid Id { get; set; }
        public string Name { get; set; }
        public string ListUrl { get; set; }
        public string SourceType { get; set; }  // "api", "rss", "html"
    }
}

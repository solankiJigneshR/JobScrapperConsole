using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace JobScrapper.Models
{
    public class JobDto
    {
        public string JobTitle { get; set; }
        public string ShortDescription { get; set; }
        public string Company { get; set; }
        public string Location { get; set; }
        public string Salary { get; set; }
        public string JobType { get; set; }
        public string Category { get; set; }
        public string ExperienceLevel { get; set; }
        public string ApplyUrl { get; set; }
        public string SourceSite { get; set; }
        public string SourceJobId { get; set; }
        public DateTime? PostedDate { get; set; }
    }
}

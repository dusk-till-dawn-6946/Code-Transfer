using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Data;
using System.Data.OracleClient;

namespace ATTENDANCE_AUTOMAILER.Helper
{
    class Models
    {

    }

    public class StageRecord
    {
        public string BatchId { get; set; }

        public string LocationCode { get; set; }

        public string SafetyPassNo { get; set; }

        public string WorkerName { get; set; }

        public string NatureOfWork { get; set; }

        public string Shift { get; set; }

        public string VendorCode { get; set; }

        public string VendorName { get; set; }

        public string CaCoName { get; set; }

        public string Department { get; set; }

        public string WorkOrderNo { get; set; }

        public string InTime { get; set; }

        public string OutTime { get; set; }

        public string TotalHours { get; set; }

        public string TotalDays { get; set; }

        public string AttendanceDay { get; set; }

        public string StartDate { get; set; }

        public string EndDate { get; set; }

        public string Status { get; set; }

        public string Remarks { get; set; }

        public string ReportType { get; set; }

        public string PendingOnly { get; set; }
    }

    public class BatchRequest
    {
        public DateTime RunDate { get; set; }
        public string LocationCode { get; set; }
        public string ImpactLevel { get; set; }
        public string Shift { get; set; }
        public string ShiftList { get; set; }
        public bool IsManualRun { get; set; }
        public bool NoMail { get; set; }
    }

    public class ReportDefinition
    {
        public string ReportType { get; set; }

        public string SheetName { get; set; }

        public string PendingSheetName { get; set; }

        public string DisplayName { get; set; }
    }

    public class LocationImpactConfig
    {
        public string CompanyCode { get; set; }
        public string ImpactLevel { get; set; }
        public string DepartmentCodes { get; set; }
    }

    public class DepartmentMailMapping
    {
        public string CompanyCode { get; set; }

        public string DepartmentCode { get; set; }

        public string MailId { get; set; }

        public string ImpactLevel { get; set; }
    }
}

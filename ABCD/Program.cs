using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.OracleClient;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;
using ClosedXML.Excel;
using ATTENDANCE_AUTOMAILER.Helper;



namespace ATTENDANCE_AUTOMAILER
{
    internal class Program
    {
        private const string BatchName = "ATTENDANCE_AUTOMAILER";
        private const string ShiftWiseAttendanceReportType = "SHIFT_WISE_ATTENDANCE";
        private const int FirstHeaderRow = 6;
        private const int MailPreviewRowCount = 3;
        private const string OutputDirectory = "Output";
        private const string MailFrom = "clm.support@tatasteel.com";
        private const string SmtpHost = "144.0.11.253";
        private const int SmtpPort = 25;
        private const bool SmtpEnableSsl = false;
        private const int SmtpTimeout = 100000;

        private static readonly string connection = ConfigurationManager.ConnectionStrings["OraConnGatepass"].ConnectionString;

        private static readonly string[] ReportColumnHeaders =
        {
            "Safety Pass No", "Worker Name", "Department", "Vendor Name", "Nature Of Work",
            "Shift", "Work Order No", "CA / CO Name", "In Time", "Out Time",
            "Total Hours", "Total Days", "Attendance Day", "Start Date", "End Date",
            "Status", "Remarks"
        };

        private static readonly string[] ShiftCategories = { "A", "B", "C", "G", "U" };

        private class WorkbookContent
        {
            public string FileName { get; set; }

            public byte[] Content { get; set; }
        }

        private const string ExcelContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

        static void Main(string[] args)
        {
            string batchId = string.Empty;
            DateTime batchStartTime = DateTime.Now;

            try
            {
                BatchRequest request = ParseArguments(args);
                request.ShiftList = GetShiftList(request);

                batchId = "ATT_" + request.RunDate.ToString("yyyyMMdd") + "_" + DateTime.Now.ToString("HHmmss");

                Console.WriteLine(new string('=', 120));
                Console.WriteLine("ATTENDANCE_AUTOMAILER");
                Console.WriteLine("Start time          : " + DateTime.Now.ToString("dd-MM-yyyy HH:mm:ss"));
                Console.WriteLine("Batch id            : " + batchId);
                Console.WriteLine("Run date            : " + request.RunDate.ToString("dd-MM-yyyy"));
                Console.WriteLine("Shift list          : " + request.ShiftList);
                Console.WriteLine("Location filter     : " + (string.IsNullOrWhiteSpace(request.LocationCode) ? "ALL" : request.LocationCode));
                Console.WriteLine("Impact level filter : " + (string.IsNullOrWhiteSpace(request.ImpactLevel) ? "ALL" : request.ImpactLevel));
                Console.WriteLine("Mail mode           : " + (request.NoMail ? "NO MAIL, files written to disk" : "SEND MAIL"));
                Console.WriteLine(new string('=', 120));

                BatchLogger.Log(batchId, "ATTENDANCE_AUTOMAILER", request.RunDate, null, null, request.ShiftList, "BATCH_START", "STARTED", "Batch execution started. Batch id: " + batchId + ". Run date: " + request.RunDate.ToString("dd-MM-yyyy") + ". Shift list: " + request.ShiftList + ". Location: " + (string.IsNullOrWhiteSpace(request.LocationCode) ? "ALL" : request.LocationCode) + ". Impact level: " + (string.IsNullOrWhiteSpace(request.ImpactLevel) ? "ALL" : request.ImpactLevel) + ". Mail mode: " + (request.NoMail ? "NO MAIL, files only" : "SEND MAIL"));

                List<LocationImpactConfig> configurations = GetLocationConfigurations();

                BatchLogger.Log(batchId, "ATTENDANCE_AUTOMAILER", request.RunDate, null, null, request.ShiftList, "LOCATION_LOOKUP", "COMPLETED", "Location and impact configuration loaded from T_CEMP_TYPE_MASTER: " + configurations.Count + " row(s)");

                if (!string.IsNullOrWhiteSpace(request.LocationCode))
                    configurations = configurations.Where(x => x.CompanyCode == request.LocationCode).ToList();

                if (!string.IsNullOrWhiteSpace(request.ImpactLevel))
                    configurations = configurations.Where(x => x.ImpactLevel == request.ImpactLevel).ToList();

                BatchLogger.Log(batchId, "ATTENDANCE_AUTOMAILER", request.RunDate, null, null, request.ShiftList, "LOCATION_LOOKUP", configurations.Count == 0 ? "SKIPPED" : "COMPLETED", "Location and impact rows selected for execution: " + configurations.Count);

                var impactGroups = configurations.GroupBy(x => x.ImpactLevel).OrderBy(x => x.Key).ToList();

                foreach (var impactGroup in impactGroups)
                {
                    int maxDegree = GetMaxDegreeOfParallelism(impactGroup.Key);

                    BatchLogger.Log(batchId, "ATTENDANCE_AUTOMAILER", request.RunDate, null, impactGroup.Key, request.ShiftList, "IMPACT_LEVEL", "STARTED", "Impact execution started. Impact level: " + impactGroup.Key + ". Locations: " + impactGroup.Count() + ". Parallel limit: " + maxDegree);

                    Parallel.ForEach(impactGroup, new ParallelOptions { MaxDegreeOfParallelism = maxDegree }, location =>
                    {
                        try
                        {
                            BatchLogger.Log(batchId, "ATTENDANCE_AUTOMAILER", request.RunDate, location.CompanyCode, impactGroup.Key, request.ShiftList, "PROCEDURE_EXECUTION", "STARTED", "Procedure execution started");

                            ExecuteAttendanceProcedure(batchId, location.CompanyCode, request.RunDate.ToString("dd-MM-yyyy"), location.DepartmentCodes, 5, 9, request.ShiftList);

                            BatchLogger.Log(batchId, "ATTENDANCE_AUTOMAILER", request.RunDate, location.CompanyCode, impactGroup.Key, request.ShiftList, "PROCEDURE_EXECUTION", "COMPLETED", "Procedure execution completed");
                        }
                        catch (Exception ex)
                        {
                            BatchLogger.Log(batchId, "ATTENDANCE_AUTOMAILER", request.RunDate, location.CompanyCode, impactGroup.Key, request.ShiftList, "PROCEDURE_EXECUTION", "FAILED", ex.Message, ex.Message, ex.ToString());
                        }
                    });

                    BatchLogger.Log(batchId, "ATTENDANCE_AUTOMAILER", request.RunDate, null, impactGroup.Key, request.ShiftList, "IMPACT_LEVEL", "COMPLETED", "Impact execution completed. Impact level: " + impactGroup.Key);
                }

                BatchLogger.Log(batchId, "ATTENDANCE_AUTOMAILER", request.RunDate, null, null, request.ShiftList, "BATCH_COMPLETE", "COMPLETED", "Stage table generation completed");

                ProcessLocationWorkbooksAndMails(batchId, request);

                BatchLogger.Log(batchId, "ATTENDANCE_AUTOMAILER", request.RunDate, null, null, request.ShiftList, "BATCH_COMPLETE", "COMPLETED", (request.NoMail
                    ? "Workbook generation, mail body generation and mail drop completed (noMail mode)"
                    : "Workbook generation, mail preview and mail delivery completed") + ". Elapsed time: " + (DateTime.Now - batchStartTime).ToString(@"hh\:mm\:ss"));

                Console.WriteLine(new string('=', 120));
                Console.WriteLine("Batch finished at " + DateTime.Now.ToString("dd-MM-yyyy HH:mm:ss") + ". Elapsed time: " + (DateTime.Now - batchStartTime).ToString(@"hh\:mm\:ss") + ".");
                Console.WriteLine(new string('=', 120));
            }
            catch (Exception ex)
            {
                BatchLogger.Log(batchId, "ATTENDANCE_AUTOMAILER", DateTime.Now, null, null, null, "BATCH_ERROR", "FAILED", ex.Message, ex.Message, ex.ToString());
            }
        }

        private static int GetMaxDegreeOfParallelism(string impactLevel)
        {
            if (string.IsNullOrWhiteSpace(impactLevel))
            {
                return 5;
            }

            switch (impactLevel.Trim().ToUpper())
            {
                case "H":
                case "HI":
                case "HIG":
                case "HIGH":
                    return 1;

                case "M":
                case "ME":
                case "MED":
                case "MEDI":
                case "MEDIU":
                case "MEDIUM":
                    return 3;

                case "L":
                case "LO":
                case "LOW":
                    return 5;

                default:
                    return 5;
            }
        }

        private static string GetShiftList(BatchRequest request)
        {
            if (!string.IsNullOrWhiteSpace(request.Shift))
                return request.Shift.ToUpper();

            TimeSpan now = DateTime.Now.TimeOfDay;

            if (now >= new TimeSpan(5, 0, 0) && now <= new TimeSpan(5, 30, 0)) return "C|U";
            if (now >= new TimeSpan(13, 0, 0) && now <= new TimeSpan(13, 30, 0)) return "A|G|U";
            if (now >= new TimeSpan(21, 0, 0) && now <= new TimeSpan(21, 30, 0)) return "B|U";

            throw new Exception("Shift mapping could not be derived from execution time.");
        }

        private static BatchRequest ParseArguments(string[] args)
        {
            BatchRequest request = new BatchRequest();
            request.RunDate = DateTime.Today.AddDays(-1);

            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i].ToLower())
                {
                    case "--date": request.RunDate = DateTime.ParseExact(args[++i], "dd-MM-yyyy", CultureInfo.InvariantCulture); break;
                    case "--location": request.LocationCode = args[++i]; break;
                    case "--impact": request.ImpactLevel = args[++i]; break;
                    case "--shift": request.Shift = args[++i]; break;
                    case "--nomail": request.NoMail = true; break;
                    case "--no-mail": request.NoMail = true; break;
                }
            }

            request.IsManualRun = args.Length > 0;
            return request;
        }

        private static List<LocationImpactConfig> GetLocationConfigurations()
        {
            List<LocationImpactConfig> configurations = new List<LocationImpactConfig>();

            string sql = @"
                SELECT
                    COMPANY_CODE,
                    IMPACT_LEVEL,
                    LISTAGG(DEPARTMENT_CODE, '|')
                        WITHIN GROUP (ORDER BY DEPARTMENT_CODE) AS DEPT_CODES
                FROM
                (
                    SELECT DISTINCT
                        CTM_VALUE AS COMPANY_CODE,
                        CTM_MAP   AS IMPACT_LEVEL,
                        CTM_SEQ   AS DEPARTMENT_CODE
                    FROM HRACE.T_CEMP_TYPE_MASTER
                    WHERE CTM_TYPE = 'BATCH-ATNDNC-MAIL'
                      AND CTM_STATUS = 'A'
                )
                GROUP BY
                    COMPANY_CODE,
                    IMPACT_LEVEL
                ORDER BY
                    COMPANY_CODE,
                    IMPACT_LEVEL";

            using (OracleConnection con = new OracleConnection(connection))
            {
                con.Open();

                using (OracleCommand cmd = new OracleCommand(sql, con))
                {
                    using (OracleDataReader dr = cmd.ExecuteReader())
                    {
                        while (dr.Read())
                        {
                            configurations.Add(new LocationImpactConfig
                            {
                                CompanyCode = Convert.ToString(dr["COMPANY_CODE"]),
                                ImpactLevel = Convert.ToString(dr["IMPACT_LEVEL"]),
                                DepartmentCodes = Convert.ToString(dr["DEPT_CODES"])
                            });
                        }
                    }
                }
            }

            return configurations;
        }

        public static class BatchLogger
        {
            private static readonly object ConsoleLock = new object();

            public static void Log(string batchId, string batchName, DateTime runDate, string locationCode, string impactLevel, string shiftList, string stepName, string status, string message, string errorMessage = null, string stackTrace = null)
            {
                WriteToConsole(locationCode, impactLevel, stepName, status, message, errorMessage);

                try
                {
                    using (OracleConnection con = new OracleConnection(connection))
                    {
                        con.Open();
                        string sql = @"INSERT INTO HRACE.T_BATCH_EXECUTION_LOG
                        (LOG_ID,BATCH_ID,BATCH_NAME,RUN_DATE,LOCATION_CODE,IMPACT_LEVEL,SHIFT_LIST,STEP_NAME,STATUS,MESSAGE,ERROR_MESSAGE,STACK_TRACE,CREATED_BY,CREATED_DATE)
                        VALUES
                        (SYS_GUID(),:BATCH_ID,:BATCH_NAME,:RUN_DATE,:LOCATION_CODE,:IMPACT_LEVEL,:SHIFT_LIST,:STEP_NAME,:STATUS,:MESSAGE,:ERROR_MESSAGE,:STACK_TRACE,'SYSTEM',SYSDATE)";

                        using (OracleCommand cmd = new OracleCommand(sql, con))
                        {
                            cmd.Parameters.Add("BATCH_ID", OracleType.VarChar).Value = batchId;
                            cmd.Parameters.Add("BATCH_NAME", OracleType.VarChar).Value = batchName;
                            cmd.Parameters.Add("RUN_DATE", OracleType.DateTime).Value = runDate;
                            cmd.Parameters.Add("LOCATION_CODE", OracleType.VarChar).Value = (object)locationCode ?? DBNull.Value;
                            cmd.Parameters.Add("IMPACT_LEVEL", OracleType.VarChar).Value = (object)impactLevel ?? DBNull.Value;
                            cmd.Parameters.Add("SHIFT_LIST", OracleType.VarChar).Value = (object)shiftList ?? DBNull.Value;
                            cmd.Parameters.Add("STEP_NAME", OracleType.VarChar).Value = stepName;
                            cmd.Parameters.Add("STATUS", OracleType.VarChar).Value = status;
                            cmd.Parameters.Add("MESSAGE", OracleType.VarChar).Value = (object)message ?? DBNull.Value;
                            cmd.Parameters.Add("ERROR_MESSAGE", OracleType.VarChar).Value = (object)errorMessage ?? DBNull.Value;
                            cmd.Parameters.Add("STACK_TRACE", OracleType.VarChar).Value = (object)stackTrace ?? DBNull.Value;
                            cmd.ExecuteNonQuery();
                        }
                    }
                }
                catch (Exception ex)
                {
                    lock (ConsoleLock)
                    {
                        Console.WriteLine("           Database log failed: " + ex.Message);
                    }
                }
            }

            private static void WriteToConsole(string locationCode, string impactLevel, string stepName, string status, string message, string errorMessage)
            {
                StringBuilder line = new StringBuilder();

                line.Append(DateTime.Now.ToString("HH:mm:ss"));
                line.Append(" | ");
                line.Append((stepName ?? string.Empty).PadRight(22));
                line.Append(" | ");
                line.Append((status ?? string.Empty).PadRight(10));
                line.Append(" | ");

                if (!string.IsNullOrWhiteSpace(locationCode))
                {
                    line.Append("LOC=");
                    line.Append(locationCode);
                    line.Append(" | ");
                }

                if (!string.IsNullOrWhiteSpace(impactLevel))
                {
                    line.Append("IMPACT=");
                    line.Append(impactLevel);
                    line.Append(" | ");
                }

                line.Append(message ?? string.Empty);

                lock (ConsoleLock)
                {
                    Console.WriteLine(line.ToString());

                    if (!string.IsNullOrWhiteSpace(errorMessage))
                    {
                        Console.WriteLine("           Error: " + errorMessage);
                    }

                    Console.Out.Flush();
                }
            }
        }


        private static void ExecuteAttendanceProcedure(string batchId, string locationCode, string startDate, string deptCodes, int cutoffHour, int gapHours, string shiftList)
        {
            using (OracleConnection con = new OracleConnection(connection))
            {
                con.Open();
                using (OracleCommand cmd = new OracleCommand("HRACE.PRC_GENERATE_ATTENDANCE_AUTOMAIL_STAGE", con))
                {
                    cmd.CommandType = CommandType.StoredProcedure;
                    cmd.CommandTimeout = 0;
                    cmd.Parameters.Add("P_BATCH_ID", OracleType.VarChar).Value = batchId;
                    cmd.Parameters.Add("P_LOCATIONCODE", OracleType.VarChar).Value = locationCode;
                    cmd.Parameters.Add("P_STARTDATE", OracleType.VarChar).Value = startDate;
                    cmd.Parameters.Add("P_DEPT_CODES", OracleType.VarChar).Value = deptCodes;
                    cmd.Parameters.Add("P_CUTOFF_HOUR", OracleType.Number).Value = cutoffHour;
                    cmd.Parameters.Add("P_GAP_HOURS", OracleType.Number).Value = gapHours;
                    cmd.Parameters.Add("P_SHIFT_LIST", OracleType.VarChar).Value = shiftList;
                    cmd.ExecuteNonQuery();
                }
            }
        }


        private static List<StageRecord> GetStageData(string batchId, string locationCode)
        {
            List<StageRecord> result = new List<StageRecord>();

            using (OracleConnection con = new OracleConnection(connection))
            {
                con.Open();
                string sql = @"SELECT * FROM HRACE.ATT_AUTO_MAIL_BATCH_STAGE WHERE BATCH_ID = :P_BATCH_ID AND LOCATION_CODE = :P_LOCATION_CODE";

                using (OracleCommand cmd = new OracleCommand(sql, con))
                {
                    cmd.Parameters.Add("P_BATCH_ID", OracleType.VarChar).Value = batchId;
                    cmd.Parameters.Add("P_LOCATION_CODE", OracleType.VarChar).Value = locationCode;

                    using (OracleDataReader dr = cmd.ExecuteReader())
                    {
                        while (dr.Read())
                        {
                            result.Add(new StageRecord
                            {
                                    BatchId = Convert.ToString(dr["BATCH_ID"]),
                                    LocationCode = Convert.ToString(dr["LOCATION_CODE"]),
                                    SafetyPassNo = Convert.ToString(dr["SAFETY_PASS_NO"]),
                                    WorkerName = Convert.ToString(dr["WORKER_NAME"]),
                                    NatureOfWork = Convert.ToString(dr["NATURE_OF_WORK"]),
                                    Shift = Convert.ToString(dr["SHIFT"]),
                                    VendorCode = Convert.ToString(dr["VENDOR_CODE"]),
                                    VendorName = Convert.ToString(dr["VENDOR_NAME"]),
                                    CaCoName = Convert.ToString(dr["CA_CO_NAME"]),
                                    Department = Convert.ToString(dr["DEPARTMENT"]),
                                    WorkOrderNo = Convert.ToString(dr["WORK_ORDER_NO"]),
                                    InTime = Convert.ToString(dr["IN_TIME"]),
                                    OutTime = Convert.ToString(dr["OUT_TIME"]),
                                    TotalHours = Convert.ToString(dr["TOTAL_HOURS"]),
                                    TotalDays = Convert.ToString(dr["TOTAL_DAYS"]),
                                    AttendanceDay = Convert.ToString(dr["ATTENDANCE_DAY"]),
                                    StartDate = Convert.ToString(dr["START_DATE"]),
                                    EndDate = Convert.ToString(dr["END_DATE"]),
                                    Status = Convert.ToString(dr["STATUS"]),
                                    Remarks = Convert.ToString(dr["REMARKS"]),
                                    ReportType = Convert.ToString(dr["REPORT_TYPE"]),
                                    PendingOnly = Convert.ToString(dr["PENDING_ONLY"])
                            });
                        }
                    }
                }
            }

            return result;
        }

        private static List<string> GetBatchLocations(string batchId)
        {
            List<string> locations = new List<string>();
            string sql = @"SELECT DISTINCT LOCATION_CODE FROM HRACE.ATT_AUTO_MAIL_BATCH_STAGE WHERE BATCH_ID = :P_BATCH_ID";
            using (OracleConnection con = new OracleConnection(connection))
            {
                con.Open();

                using (OracleCommand cmd = new OracleCommand(sql, con))
                { 
                    cmd.Parameters.Add("P_BATCH_ID", OracleType.VarChar).Value =batchId;

                    using (OracleDataReader dr = cmd.ExecuteReader())
                    {
                        while (dr.Read())
                        {
                            locations.Add(dr["LOCATION_CODE"].ToString());
                        }
                    }
                }
            }

            return locations;
        }

        private static List<DepartmentMailMapping> GetDepartmentMailMappings()
        {
            List<DepartmentMailMapping> mappings = new List<DepartmentMailMapping>();

            string sql = @"
                select
                    CTM_TYPE_CODE as PERSONAL_NUMBER,
                    CTM_TYPE_DESC AS MAIL_ID,
                    CTM_VALUE AS COMPANY_CODE,
                    CTM_SEQ AS DEPARTMENT_CODE,
                    CTM_MAP AS IMPACT_LEVEL
                from
                    hrace.t_cemp_type_master
                WHERE
                    CTM_TYPE = 'BATCH-ATNDNC-MAIL'
                    AND CTM_STATUS = 'A'";

            using (OracleConnection con = new OracleConnection(connection))
            {
                con.Open();

                using (OracleCommand cmd = new OracleCommand(sql, con))
                {
                    using (OracleDataReader dr = cmd.ExecuteReader())
                    {
                        while (dr.Read())
                        {
                            mappings.Add(new DepartmentMailMapping
                            {
                                CompanyCode = Convert.ToString(dr["COMPANY_CODE"]),
                                DepartmentCode = Convert.ToString(dr["DEPARTMENT_CODE"]),
                                MailId = Convert.ToString(dr["MAIL_ID"]),
                                ImpactLevel = Convert.ToString(dr["IMPACT_LEVEL"])
                            });
                        }
                    }
                }
            }

            return mappings;
        }

        private static string GetReportDisplayName(string reportType)
        {
            switch (reportType)
            {
                case "MORE_THAN_12":
                    return "Overstay - High Concern";

                case "MORE_THAN_12_LESS_THAN_9":
                    return "Overstay - Medium Concern";

                case "CONTINUOUS_SHIFT_DUTY":
                    return "Continuous Shift Duty";

                case "CONSEQUTIVE_10_DAYS":
                    return "Consecutive 10 Day Attendance";

                case "SHIFT_WISE_ATTENDANCE":
                    return "Shift Wise Attendance";

                default:
                    return reportType;
            }
        }

        private static List<ReportDefinition> GetReportDefinitions()
        {
            List<ReportDefinition> definitions = new List<ReportDefinition>();

            definitions.Add(new ReportDefinition
            {
                ReportType = "MORE_THAN_12",
                SheetName = "MoreThan12",
                PendingSheetName = "MoreThan12Pending",
                DisplayName = GetReportDisplayName("MORE_THAN_12")
            });

            definitions.Add(new ReportDefinition
            {
                ReportType = "MORE_THAN_12_LESS_THAN_9",
                SheetName = "MoreThan9To12",
                PendingSheetName = "MoreThan9To12Pending",
                DisplayName = GetReportDisplayName("MORE_THAN_12_LESS_THAN_9")
            });

            definitions.Add(new ReportDefinition
            {
                ReportType = "CONTINUOUS_SHIFT_DUTY",
                SheetName = "ContinuousDuty",
                PendingSheetName = "ContinuousDutyPending",
                DisplayName = GetReportDisplayName("CONTINUOUS_SHIFT_DUTY")
            });

            definitions.Add(new ReportDefinition
            {
                ReportType = "CONSEQUTIVE_10_DAYS",
                SheetName = "Consecutive10Days",
                PendingSheetName = "Consecutive10DaysPending",
                DisplayName = GetReportDisplayName("CONSEQUTIVE_10_DAYS")
            });

            return definitions;
        }

        private static bool IsPendingRow(StageRecord record)
        {
            return string.Equals((record.PendingOnly ?? string.Empty).Trim(), "Y", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsReportType(StageRecord record, string reportType)
        {
            return string.Equals((record.ReportType ?? string.Empty).Trim(), reportType, StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeShift(StageRecord record)
        {
            return (record.Shift ?? string.Empty).Trim().ToUpper();
        }

        private static List<StageRecord> GetReportRows(List<StageRecord> data, string reportType, bool pendingOnly)
        {
            return data.Where(x => IsReportType(x, reportType) && IsPendingRow(x) == pendingOnly)
                       .OrderBy(x => x.AttendanceDay)
                       .ThenBy(x => x.WorkerName)
                       .ToList();
        }

        private static List<StageRecord> GetShiftWiseRows(List<StageRecord> data, string shiftCategory)
        {
            return data.Where(x => IsReportType(x, ShiftWiseAttendanceReportType) && NormalizeShift(x) == shiftCategory)
                       .OrderBy(x => x.AttendanceDay)
                       .ThenBy(x => x.WorkerName)
                       .ToList();
        }


        private static WorkbookContent BuildLocationWorkbook(string locationCode, DateTime runDate, List<StageRecord> data)
        {
            if (data == null || data.Count == 0)
            {
                return null;
            }

            using (XLWorkbook workbook = new XLWorkbook())
            {
                using (MemoryStream stream = new MemoryStream())
                {
                    CreateSummarySheet(workbook, locationCode, data, runDate);

                    CreateReportSheets(workbook, locationCode, data, runDate);

                    workbook.SaveAs(stream);

                    WorkbookContent result = new WorkbookContent();
                    result.FileName = "ViolationReport_" + DateTime.Now.ToString("yyyyMMddHHmmss") + ".xlsx";
                    result.Content = stream.ToArray();

                    return result;
                }
            }
        }

        private static string EnsureWorkbookFile(string batchId, BatchRequest request, string locationCode, DepartmentMailMapping department, WorkbookContent workbook, string savedPath)
        {
            if (!string.IsNullOrWhiteSpace(savedPath))
            {
                return savedPath;
            }

            if (workbook == null || workbook.Content == null || workbook.Content.Length == 0)
            {
                return null;
            }

            try
            {
                string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, OutputDirectory, "ATTACHMENT", DateTime.Now.ToString("yyyyMMdd"), locationCode);

                Directory.CreateDirectory(folder);

                string fullPath = Path.Combine(folder, workbook.FileName);

                File.WriteAllBytes(fullPath, workbook.Content);

                BatchLogger.Log(batchId, BatchName, request.RunDate, locationCode, department.ImpactLevel, request.ShiftList, "WORKBOOK_GENERATION", "COMPLETED", "Workbook saved to disk: " + fullPath);

                return fullPath;
            }
            catch (Exception ex)
            {
                BatchLogger.Log(batchId, BatchName, request.RunDate, locationCode, department.ImpactLevel, request.ShiftList, "WORKBOOK_GENERATION", "FAILED", "Workbook save to disk failed for department " + department.DepartmentCode, ex.Message, ex.ToString());

                return null;
            }
        }

        private static void CreateSummarySheet(XLWorkbook workbook, string locationCode, List<StageRecord> data, DateTime runDate)
        {
            IXLWorksheet sheet = workbook.Worksheets.Add("Summary");
            const int columnCount = 2;

            WriteSheetTitle(sheet, "Attendance Violation Report - Summary", locationCode, runDate, columnCount);

            sheet.Cell(FirstHeaderRow, 1).Value = "Report Name";
            sheet.Cell(FirstHeaderRow, 2).Value = "Count";

            ApplyHeaderStyle(sheet.Range(FirstHeaderRow, 1, FirstHeaderRow, columnCount));

            int row = FirstHeaderRow + 1;

            foreach (ReportDefinition definition in GetReportDefinitions())
            {
                int count = data.Count(x => IsReportType(x, definition.ReportType) && !IsPendingRow(x));

                if (count == 0)
                {
                    continue;
                }

                sheet.Cell(row, 1).Value = definition.DisplayName;
                sheet.Cell(row, 2).Value = count;
                sheet.Cell(row, 2).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                ApplyDataRowStyle(sheet.Range(row, 1, row, columnCount), row - FirstHeaderRow);

                row++;
            }

            foreach (string shiftCategory in ShiftCategories)
            {
                int count = GetShiftWiseRows(data, shiftCategory).Count;

                if (count == 0)
                {
                    continue;
                }

                sheet.Cell(row, 1).Value = GetReportDisplayName(ShiftWiseAttendanceReportType) + " - " + shiftCategory;
                sheet.Cell(row, 2).Value = count;
                sheet.Cell(row, 2).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                ApplyDataRowStyle(sheet.Range(row, 1, row, columnCount), row - FirstHeaderRow);

                row++;
            }

            FinishSheet(sheet, FirstHeaderRow, row - 1, columnCount);
        }

        private static void CreateReportSheets(XLWorkbook workbook, string locationCode, List<StageRecord> data, DateTime runDate)
        {
            foreach (ReportDefinition definition in GetReportDefinitions())
            {
                List<StageRecord> reportRows = GetReportRows(data, definition.ReportType, false);

                if (reportRows.Count > 0)
                {
                    CreateReportSheet(workbook, definition.SheetName, definition.DisplayName, locationCode, runDate, reportRows);
                }

                List<StageRecord> pendingRows = GetReportRows(data, definition.ReportType, true);

                if (pendingRows.Count > 0)
                {
                    CreateReportSheet(workbook, definition.PendingSheetName, definition.DisplayName + " - Pending", locationCode, runDate, pendingRows);
                }
            }

            foreach (string shiftCategory in ShiftCategories)
            {
                List<StageRecord> shiftRows = GetShiftWiseRows(data, shiftCategory);

                if (shiftRows.Count == 0)
                {
                    continue;
                }

                CreateReportSheet(workbook, "Shift_" + shiftCategory, GetReportDisplayName(ShiftWiseAttendanceReportType) + " - Shift " + shiftCategory, locationCode, runDate, shiftRows);
            }
        }

        private static void CreateReportSheet(XLWorkbook workbook, string sheetName, string sheetTitle, string locationCode, DateTime runDate, List<StageRecord> rows)
        {
            if (rows == null || rows.Count == 0)
            {
                return;
            }

            IXLWorksheet sheet = workbook.Worksheets.Add(sheetName);
            int columnCount = ReportColumnHeaders.Length;

            WriteSheetTitle(sheet, sheetTitle, locationCode, runDate, columnCount);

            for (int i = 0; i < columnCount; i++)
            {
                sheet.Cell(FirstHeaderRow, i + 1).Value = ReportColumnHeaders[i];
            }

            ApplyHeaderStyle(sheet.Range(FirstHeaderRow, 1, FirstHeaderRow, columnCount));

            int row = FirstHeaderRow + 1;
            int dataIndex = 0;

            foreach (StageRecord record in rows)
            {
                WriteReportRow(sheet, row, columnCount, record);

                ApplyDataRowStyle(sheet.Range(row, 1, row, columnCount), dataIndex);

                row++;
                dataIndex++;
            }

            FinishSheet(sheet, FirstHeaderRow, row - 1, columnCount);
        }

        private static void WriteSheetTitle(IXLWorksheet sheet, string title, string locationCode, DateTime runDate, int columnCount)
        {
            IXLRange titleRange = sheet.Range(1, 1, 1, columnCount);
            titleRange.Merge();

            sheet.Cell(1, 1).Value = title;
            sheet.Cell(1, 1).Style.Font.Bold = true;
            sheet.Cell(1, 1).Style.Font.FontSize = 14;
            sheet.Cell(1, 1).Style.Font.FontColor = XLColor.White;
            sheet.Cell(1, 1).Style.Fill.BackgroundColor = XLColor.FromHtml("#1F4E78");
            sheet.Cell(1, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            sheet.Cell(1, 1).Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            sheet.Row(1).Height = 24;

            WriteMetaRow(sheet, 2, columnCount, "Location", string.IsNullOrWhiteSpace(locationCode) ? "-" : locationCode);
            WriteMetaRow(sheet, 3, columnCount, "Report Date", runDate.ToString("dd-MM-yyyy"));
            WriteMetaRow(sheet, 4, columnCount, "Generated On", DateTime.Now.ToString("dd-MM-yyyy HH:mm:ss"));

            sheet.Cell(5, 1).Value = string.Empty;
        }

        private static void WriteMetaRow(IXLWorksheet sheet, int row, int columnCount, string label, string value)
        {
            sheet.Cell(row, 1).Value = label;
            sheet.Cell(row, 1).Style.Font.Bold = true;

            if (columnCount > 1)
            {
                IXLRange valueRange = sheet.Range(row, 2, row, columnCount);
                valueRange.Merge();
                valueRange.Value = value;
            }
            else
            {
                sheet.Cell(row, 2).Value = value;
            }
        }

        private static void WriteReportRow(IXLWorksheet sheet, int row, int columnCount, StageRecord record)
        {
            object[] values =
            {
                record.SafetyPassNo, record.WorkerName, record.Department, record.VendorName, record.NatureOfWork,
                record.Shift, record.WorkOrderNo, record.CaCoName, record.InTime, record.OutTime,
                record.TotalHours, record.TotalDays, record.AttendanceDay, record.StartDate, record.EndDate,
                record.Status, record.Remarks
            };

            for (int i = 0; i < columnCount && i < values.Length; i++)
            {
                sheet.Cell(row, i + 1).Value = values[i] ?? string.Empty;
            }
        }

        private static void ApplyHeaderStyle(IXLRange headerRange)
        {
            headerRange.Style.Font.Bold = true;
            headerRange.Style.Font.FontColor = XLColor.White;
            headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#1F4E78");
            headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            headerRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            headerRange.Style.Alignment.WrapText = true;
            headerRange.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
            headerRange.Style.Border.BottomBorderColor = XLColor.FromHtml("#123754");
        }

        private static void ApplyDataRowStyle(IXLRange rowRange, int dataIndex)
        {
            rowRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;

            if (dataIndex % 2 != 0)
            {
                rowRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#F2F6FC");
            }

            rowRange.Style.Border.BottomBorder = XLBorderStyleValues.Hair;
            rowRange.Style.Border.BottomBorderColor = XLColor.FromHtml("#BFBFBF");
        }

        private static void FinishSheet(IXLWorksheet sheet, int headerRow, int lastRow, int columnCount)
        {
            if (lastRow > headerRow)
            {
                sheet.Range(headerRow, 1, lastRow, columnCount).SetAutoFilter();
            }

            sheet.SheetView.FreezeRows(headerRow);

            if (lastRow >= headerRow)
            {
                sheet.Columns().AdjustToContents(headerRow, lastRow);

                foreach (IXLColumn column in sheet.ColumnsUsed())
                {
                    if (column.Width < 10)
                    {
                        column.Width = 10;
                    }

                    if (column.Width > 45)
                    {
                        column.Width = 45;
                    }
                }
            }

            sheet.Style.Font.FontName = "Calibri";
            sheet.Style.Font.FontSize = 10;
        }


        private static void ProcessLocationWorkbooksAndMails(string batchId, BatchRequest request)
        {
            List<string> locations;

            try
            {
                locations = GetBatchLocations(batchId);
            }
            catch (Exception ex)
            {
                BatchLogger.Log(batchId, BatchName, request.RunDate, null, null, request.ShiftList, "LOCATION_LOOKUP", "FAILED", "Stage location lookup failed", ex.Message, ex.ToString());
                return;
            }

            if (locations == null || locations.Count == 0)
            {
                BatchLogger.Log(batchId, BatchName, request.RunDate, null, null, request.ShiftList, "LOCATION_LOOKUP", "COMPLETED", "No location found in stage table");
                return;
            }

            List<DepartmentMailMapping> mailMappings;

            try
            {
                mailMappings = GetDepartmentMailMappings();
            }
            catch (Exception ex)
            {
                mailMappings = new List<DepartmentMailMapping>();
                BatchLogger.Log(batchId, BatchName, request.RunDate, null, null, request.ShiftList, "MAIL_RECIPIENT", "FAILED", "Department mail recipient query failed", ex.Message, ex.ToString());
            }

            foreach (string locationCode in locations)
            {
                try
                {
                    ProcessLocation(batchId, request, locationCode, mailMappings);
                }
                catch (Exception ex)
                {
                    BatchLogger.Log(batchId, BatchName, request.RunDate, locationCode, null, request.ShiftList, "LOCATION_PROCESSING", "FAILED", "Location processing failed", ex.Message, ex.ToString());
                }
            }
        }

        private static void ProcessLocation(string batchId, BatchRequest request, string locationCode, List<DepartmentMailMapping> mailMappings)
        {
            List<StageRecord> data;

            try
            {
                data = GetStageData(batchId, locationCode);
            }
            catch (Exception ex)
            {
                BatchLogger.Log(batchId, BatchName, request.RunDate, locationCode, null, request.ShiftList, "STAGE_RETRIEVAL", "FAILED", "Stage data retrieval failed", ex.Message, ex.ToString());
                return;
            }

            if (data == null || data.Count == 0)
            {
                BatchLogger.Log(batchId, BatchName, request.RunDate, locationCode, null, request.ShiftList, "WORKBOOK_GENERATION", "COMPLETED", "No stage rows found for location. Workbook and mail skipped");
                return;
            }

            BatchLogger.Log(batchId, BatchName, request.RunDate, locationCode, null, request.ShiftList, "WORKBOOK_GENERATION", "STARTED", "Workbook generation started");

            WorkbookContent workbook;

            try
            {
                workbook = BuildLocationWorkbook(locationCode, request.RunDate, data);
            }
            catch (Exception ex)
            {
                BatchLogger.Log(batchId, BatchName, request.RunDate, locationCode, null, request.ShiftList, "WORKBOOK_GENERATION", "FAILED", "Workbook generation failed", ex.Message, ex.ToString());
                return;
            }

            BatchLogger.Log(batchId, BatchName, request.RunDate, locationCode, null, request.ShiftList, "WORKBOOK_GENERATION", "COMPLETED", "Workbook created in memory for " + data.Count + " rows");

            List<DepartmentMailMapping> departments = mailMappings
                .Where(x => string.Equals((x.CompanyCode ?? string.Empty).Trim(), (locationCode ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase))
                .Where(x => !string.IsNullOrWhiteSpace(x.DepartmentCode))
                .GroupBy(x => x.DepartmentCode.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(x => new DepartmentMailMapping
                {
                    CompanyCode = locationCode,
                    DepartmentCode = x.First().DepartmentCode.Trim(),
                    MailId = string.Join(",", x.Select(y => y.MailId).Where(y => !string.IsNullOrWhiteSpace(y)).ToArray()),
                    ImpactLevel = x.Select(y => y.ImpactLevel).FirstOrDefault(y => !string.IsNullOrWhiteSpace(y))
                })
                .OrderBy(x => x.DepartmentCode)
                .ToList();

            if (departments.Count == 0)
            {
                BatchLogger.Log(batchId, BatchName, request.RunDate, locationCode, null, request.ShiftList, "MAIL", "COMPLETED", "No department configured for location. Mail skipped");
                return;
            }

            string savedWorkbookPath = null;

            foreach (DepartmentMailMapping department in departments)
            {
                try
                {
                    ProcessDepartmentMail(batchId, request, locationCode, department, data, workbook, ref savedWorkbookPath);
                }
                catch (Exception ex)
                {
                    BatchLogger.Log(batchId, BatchName, request.RunDate, locationCode, department.ImpactLevel, request.ShiftList, "MAIL", "FAILED", "Department " + department.DepartmentCode + " mail failed", ex.Message, ex.ToString());
                }
            }
        }

        private static void ProcessDepartmentMail(string batchId, BatchRequest request, string locationCode, DepartmentMailMapping department, List<StageRecord> data, WorkbookContent workbook, ref string savedWorkbookPath)
        {
            string departmentCode = (department.DepartmentCode ?? string.Empty).Trim();

            BatchLogger.Log(batchId, BatchName, request.RunDate, locationCode, department.ImpactLevel, request.ShiftList, "MAIL", "STARTED", "Mail processing started for department " + departmentCode);

            List<StageRecord> departmentRows = data.Where(x => IsDepartmentRow(x, departmentCode)).ToList();

            List<string> recipients = ParseMailIds(department.MailId);

            if (recipients.Count == 0)
            {
                BatchLogger.Log(batchId, BatchName, request.RunDate, locationCode, department.ImpactLevel, request.ShiftList, "MAIL", "SKIPPED", "No valid mail id mapped for department " + departmentCode + ". Mail skipped");
                return;
            }

            string subject = "Attendance Violation Report - Location " + locationCode + " - " + request.RunDate.ToString("dd-MM-yyyy");
            string mailBody = BuildMailBody(locationCode, request.RunDate, departmentCode, departmentRows);

            string mailDropPath = null;

            savedWorkbookPath = EnsureWorkbookFile(batchId, request, locationCode, department, workbook, savedWorkbookPath);

            try
            {
                mailDropPath = WriteMailDrop(locationCode, departmentCode, subject, recipients, mailBody);

                BatchLogger.Log(batchId, BatchName, request.RunDate, locationCode, department.ImpactLevel, request.ShiftList, "MAILDROP", "COMPLETED", "Mail drop created: " + mailDropPath);
            }
            catch (Exception ex)
            {
                BatchLogger.Log(batchId, BatchName, request.RunDate, locationCode, department.ImpactLevel, request.ShiftList, "MAILDROP", "FAILED", "Mail drop creation failed for department " + departmentCode, ex.Message, ex.ToString());
            }

            if (request.NoMail)
            {
                BatchLogger.Log(batchId, BatchName, request.RunDate, locationCode, department.ImpactLevel, request.ShiftList, "MAIL", "SKIPPED", "Mail skipped for department " + departmentCode + " because --noMail was passed. Files kept on disk: attachment " + DescribePath(savedWorkbookPath) + ", mail drop " + DescribePath(mailDropPath));
                return;
            }

            try
            {
                SendMail(subject, mailBody, recipients, workbook);

                BatchLogger.Log(batchId, BatchName, request.RunDate, locationCode, department.ImpactLevel, request.ShiftList, "MAIL", "COMPLETED", "Mail accepted by SMTP server for department " + departmentCode + " to " + string.Join(";", recipients.ToArray()) + ". Files kept on disk: attachment " + DescribePath(savedWorkbookPath) + ", mail drop " + DescribePath(mailDropPath));
            }
            catch (Exception ex)
            {
                BatchLogger.Log(batchId, BatchName, request.RunDate, locationCode, department.ImpactLevel, request.ShiftList, "MAIL", "FAILED", "Mail send failed for department " + departmentCode + ". Files on disk: attachment " + DescribePath(savedWorkbookPath) + ", mail drop " + DescribePath(mailDropPath), ex.Message, ex.ToString());
            }
        }

        private static string DescribePath(string path)
        {
            return string.IsNullOrWhiteSpace(path) ? "NOT WRITTEN" : path;
        }

        private static bool IsDepartmentRow(StageRecord record, string departmentCode)
        {
            if (string.IsNullOrWhiteSpace(departmentCode))
            {
                return false;
            }

            string department = (record.Department ?? string.Empty).Trim();

            if (department.Length == 0)
            {
                return false;
            }

            string code = departmentCode.Trim();

            if (string.Equals(department, code, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return department.StartsWith(code + "-", StringComparison.OrdinalIgnoreCase);
        }

        private static List<string> ParseMailIds(string mailId)
        {
            List<string> result = new List<string>();

            if (string.IsNullOrWhiteSpace(mailId))
            {
                return result;
            }

            string[] parts = mailId.Replace(';', ',').Replace('|', ',').Split(',');

            foreach (string part in parts)
            {
                string candidate = part.Trim().Trim(',', ';', '|', '\t', '\r', '\n').Trim();

                if (candidate.Length == 0)
                {
                    continue;
                }

                try
                {
                    MailAddress address = new MailAddress(candidate);

                    if (!result.Any(x => string.Equals(x, address.Address, StringComparison.OrdinalIgnoreCase)))
                    {
                        result.Add(address.Address);
                    }
                }
                catch
                {
                }
            }

            return result;
        }

        private static string BuildMailBody(string locationCode, DateTime runDate, string departmentCode, List<StageRecord> departmentRows)
        {
            StringBuilder builder = new StringBuilder();

            builder.Append("<html><head><meta http-equiv=\"Content-Type\" content=\"text/html; charset=utf-8\" />");
            builder.Append("<title>Attendance Violation Report</title></head>");
            builder.Append("<body style=\"margin:0;padding:0;background-color:#eef1f5;\">");
            builder.Append("<table width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" style=\"background-color:#eef1f5;padding:16px 0;\">");
            builder.Append("<tr><td align=\"center\">");
            builder.Append("<table width=\"920\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" style=\"background-color:#ffffff;border:1px solid #d5dbe3;font-family:Segoe UI,Arial,sans-serif;\">");

            builder.Append("<tr><td style=\"background-color:#1F4E78;padding:18px 24px;color:#ffffff;font-size:18px;font-weight:bold;\">");
            builder.Append("Attendance Violation Report");
            builder.Append("</td></tr>");

            builder.Append("<tr><td style=\"padding:12px 24px 4px 24px;color:#333333;font-size:12px;\">");
            builder.Append("<b>Location :</b> ").Append(EscapeHtml(locationCode));
            builder.Append(" &nbsp;&nbsp;|&nbsp;&nbsp; <b>Department :</b> ").Append(EscapeHtml(departmentCode));
            builder.Append(" &nbsp;&nbsp;|&nbsp;&nbsp; <b>Report Date :</b> ").Append(runDate.ToString("dd-MM-yyyy"));
            builder.Append(" &nbsp;&nbsp;|&nbsp;&nbsp; <b>Generated On :</b> ").Append(DateTime.Now.ToString("dd-MM-yyyy HH:mm:ss"));
            builder.Append("</td></tr>");

            builder.Append("<tr><td style=\"padding:8px 24px 0 24px;color:#333333;font-size:12px;line-height:18px;\">");
            builder.Append("Dear Sir / Madam,<br />");
            builder.Append("Please find below the attendance violation summary for your department for the report date ");
            builder.Append(runDate.ToString("dd-MM-yyyy"));
            builder.Append(". The complete list is available in the attached workbook.");
            builder.Append("</td></tr>");

            if (departmentRows.Count == 0)
            {
                builder.Append("<tr><td style=\"padding:16px 24px 8px 24px;color:#333333;font-size:12px;\">");
                builder.Append("<b>No violation records found for this department.</b>");
                builder.Append("</td></tr>");
            }
            else
            {
                foreach (ReportDefinition definition in GetReportDefinitions())
                {
                    List<StageRecord> rows = departmentRows
                        .Where(x => IsReportType(x, definition.ReportType))
                        .OrderBy(x => IsPendingRow(x) ? 1 : 0)
                        .ThenBy(x => x.AttendanceDay)
                        .ThenBy(x => x.WorkerName)
                        .ToList();

                    AppendMailSection(builder, definition.DisplayName, rows);
                }

                foreach (string shiftCategory in ShiftCategories)
                {
                    List<StageRecord> rows = departmentRows
                        .Where(x => IsReportType(x, ShiftWiseAttendanceReportType) && NormalizeShift(x) == shiftCategory)
                        .OrderBy(x => x.AttendanceDay)
                        .ThenBy(x => x.WorkerName)
                        .ToList();

                    AppendMailSection(builder, GetReportDisplayName(ShiftWiseAttendanceReportType) + " - Shift " + shiftCategory, rows);
                }
            }

            builder.Append("<tr><td style=\"padding:16px 24px 18px 24px;border-top:1px solid #d5dbe3;color:#666666;font-size:11px;line-height:16px;\">");
            builder.Append("This is a system generated mail from ATTENDANCE_AUTOMAILER. Please do not reply to this mail.<br />");
            builder.Append("In case of any discrepancy, please contact the Time Office.");
            builder.Append("</td></tr>");

            builder.Append("</table>");
            builder.Append("</td></tr></table>");
            builder.Append("</body></html>");

            return builder.ToString();
        }

        private static void AppendMailSection(StringBuilder builder, string sectionTitle, List<StageRecord> rows)
        {
            if (rows == null || rows.Count == 0)
            {
                return;
            }

            int pendingCount = rows.Count(x => IsPendingRow(x));

            builder.Append("<tr><td style=\"padding:14px 24px 4px 24px;\">");
            builder.Append("<div style=\"color:#1F4E78;font-size:13px;font-weight:bold;\">");
            builder.Append(EscapeHtml(sectionTitle));
            builder.Append("</div>");
            builder.Append("<div style=\"color:#666666;font-size:11px;padding-top:2px;\">Total : ");
            builder.Append(rows.Count);
            builder.Append(" &nbsp;|&nbsp; Pending : ");
            builder.Append(pendingCount);
            builder.Append("</div>");
            builder.Append("<table width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" style=\"border-collapse:collapse;margin-top:6px;font-size:11px;color:#333333;\">");

            builder.Append("<tr>");
            AppendMailHeaderCell(builder, "Safety Pass No");
            AppendMailHeaderCell(builder, "Worker Name");
            AppendMailHeaderCell(builder, "Department");
            AppendMailHeaderCell(builder, "Shift");
            AppendMailHeaderCell(builder, "In Time");
            AppendMailHeaderCell(builder, "Out Time");
            AppendMailHeaderCell(builder, "Total Hours");
            AppendMailHeaderCell(builder, "Status");
            builder.Append("</tr>");

            int index = 0;

            foreach (StageRecord record in rows.Take(MailPreviewRowCount))
            {
                string rowStyle = index % 2 == 0 ? "background-color:#ffffff;" : "background-color:#F2F6FC;";

                builder.Append("<tr style=\"").Append(rowStyle).Append("\">");
                AppendMailDataCell(builder, record.SafetyPassNo);
                AppendMailDataCell(builder, record.WorkerName);
                AppendMailDataCell(builder, record.Department);
                AppendMailDataCell(builder, record.Shift);
                AppendMailDataCell(builder, record.InTime);
                AppendMailDataCell(builder, record.OutTime);
                AppendMailDataCell(builder, record.TotalHours);
                AppendMailDataCell(builder, record.Status);
                builder.Append("</tr>");

                index++;
            }

            builder.Append("</table>");

            if (rows.Count > MailPreviewRowCount)
            {
                builder.Append("<div style=\"color:#666666;font-size:10px;padding-top:4px;\">Showing top ");
                builder.Append(MailPreviewRowCount);
                builder.Append(" of ");
                builder.Append(rows.Count);
                builder.Append(" records. Please refer the attached workbook for the full list.</div>");
            }

            builder.Append("</td></tr>");
        }

        private static void AppendMailHeaderCell(StringBuilder builder, string value)
        {
            builder.Append("<td style=\"background-color:#1F4E78;color:#ffffff;font-weight:bold;padding:6px 8px;border:1px solid #1F4E78;text-align:left;\">");
            builder.Append(EscapeHtml(value));
            builder.Append("</td>");
        }

        private static void AppendMailDataCell(StringBuilder builder, string value)
        {
            builder.Append("<td style=\"padding:5px 8px;border:1px solid #d5dbe3;\">");
            builder.Append(EscapeHtml(value));
            builder.Append("</td>");
        }

        private static string EscapeHtml(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            return value
                .Replace("&", "&amp;")
                .Replace("<", "&lt;")
                .Replace(">", "&gt;")
                .Replace("\"", "&quot;");
        }

        private static void SendMail(string subject, string body, List<string> recipients, WorkbookContent attachment)
        {
            using (MailMessage message = new MailMessage())
            {
                message.From = new MailAddress(MailFrom);

                foreach (string recipient in recipients)
                {
                    message.To.Add(new MailAddress(recipient));
                }

                message.Subject = subject;
                message.Body = body;
                message.IsBodyHtml = true;
                message.BodyEncoding = Encoding.UTF8;
                message.SubjectEncoding = Encoding.UTF8;

                if (attachment != null && attachment.Content != null && attachment.Content.Length > 0 && !string.IsNullOrWhiteSpace(attachment.FileName))
                {
                    MemoryStream attachmentStream = new MemoryStream(attachment.Content);

                    message.Attachments.Add(new Attachment(attachmentStream, attachment.FileName, ExcelContentType));
                }

                using (SmtpClient smtp = new SmtpClient())
                {
                    smtp.Host = SmtpHost;
                    smtp.Port = SmtpPort;
                    smtp.EnableSsl = SmtpEnableSsl;
                    smtp.Timeout = SmtpTimeout;
                    smtp.DeliveryMethod = SmtpDeliveryMethod.Network;
                    smtp.Send(message);
                }
            }
        }

        private static string WriteMailDrop(string locationCode, string departmentCode, string subject, List<string> recipients, string mailBody)
        {
            string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, OutputDirectory, "MAILDROP", DateTime.Now.ToString("yyyyMMdd"), locationCode);

            Directory.CreateDirectory(folder);

            string fileName = "MailBody_" + SanitizeFileName(departmentCode) + "_" + DateTime.Now.ToString("yyyyMMddHHmmss") + ".eml";

            string fullPath = Path.Combine(folder, fileName);

            StringBuilder builder = new StringBuilder();
            builder.AppendLine("From: " + MailFrom);
            builder.AppendLine("To: " + string.Join("; ", recipients.ToArray()));
            builder.AppendLine("Subject: " + subject);
            builder.AppendLine("Date: " + DateTime.Now.ToString("r"));
            builder.AppendLine("MIME-Version: 1.0");
            builder.AppendLine("Content-Type: text/html; charset=utf-8");
            builder.AppendLine("Content-Transfer-Encoding: 8bit");
            builder.AppendLine("X-Mailer: ATTENDANCE_AUTOMAILER");
            builder.AppendLine();
            builder.Append(mailBody);

            File.WriteAllText(fullPath, builder.ToString(), new UTF8Encoding(false));

            return fullPath;
        }

        private static string SanitizeFileName(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "UNKNOWN";
            }

            char[] invalidChars = Path.GetInvalidFileNameChars();
            StringBuilder builder = new StringBuilder();

            foreach (char character in value.Trim())
            {
                builder.Append(invalidChars.Contains(character) ? '_' : character);
            }

            return builder.ToString();
        }
    }
}

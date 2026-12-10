using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.OracleClient;
using System.Linq;
using System.Net.Mail;
using System.Text;
using System.Threading.Tasks;

namespace CLM_Mail
{
    class Program
    {
        
        static void Main(string[] args)
        {
            OracleConnection con = new OracleConnection(ConfigurationManager.ConnectionStrings["OraConnGatepass"].ConnectionString);
            DataTable dt = new DataTable();
            if (con.State == ConnectionState.Closed)
            {
                con.Open();
            }
            try
            {
                string sql = "select C.CMM_SUB,C.CMM_TO,C.CMM_CC,C.CMM_BODY from hrace.T_CWM_MAIL C where C.CMM_SEND_FLG='N'";
                OracleCommand cmd = new OracleCommand(sql, con);
                cmd.Parameters.Clear();              
                OracleDataAdapter da = new OracleDataAdapter(cmd);
                da.Fill(dt);
            }
            catch(Exception ex)
            {
                //Response.Write("Exception " + ex);
            }
            finally
            {
                if (con.State == ConnectionState.Open)
                {
                    con.Close();
                }
            }
            
            for (int i = 0; i <= dt.Rows.Count - 1; i++)
            {
                string subject = "";
                string mailTo = "";
                string mailCC = "";
                string mailbody = "";
                subject = dt.Rows[i][0].ToString();
                mailTo = dt.Rows[i][1].ToString();
                mailCC = dt.Rows[i][2].ToString();
                mailbody = dt.Rows[i][3].ToString();

                string[] toList = mailTo.Substring(0,mailTo.Length-1).Split(',');
                string[] ccList = mailCC.Substring(0,mailCC.Length-1).Split(',');
              

                MailMessage mm = new MailMessage();
                mm.Subject = subject;
                mm.Body = mailbody;               
                mm.IsBodyHtml = true;
                for (int j = 0; j <= toList.Count()-1; j++)
                {                   
                    mm.To.Add(toList[j]);
                }
                for (int k = 0; k <= ccList.Count() - 1; k++)
                {
                    mm.CC.Add(ccList[k]);
                }
                mm.From = new MailAddress("clm.support@tatasteel.com");
                SmtpClient smtp = new SmtpClient();
                smtp.Host = "144.0.11.253";
                try
                {
                    smtp.Send(mm);
                    
                }
                catch(Exception exy)
                {
                    break;
                }
                if (con.State == ConnectionState.Closed)
                {
                    con.Open();
                }
                try
                {
                    string updQry = "update hrace.T_CWM_MAIL set CMM_SEND_FLG='Y',CMM_MODIFIED_BY='BATCH_MAIL',CMM_MODIFIED_ON=sysdate where CMM_SUB='" + subject + "' and CMM_TO='" + mailTo + "' and CMM_CC='" + mailCC + "' and CMM_MODIFIED_BY is null";
                    OracleCommand cmdUpd = new OracleCommand(updQry, con);
                    cmdUpd.ExecuteNonQuery();
                }
                catch(Exception e)
                {

                }
                finally
                {
                    if (con.State == ConnectionState.Open)
                    {
                        con.Close();
                    }
                }

            }            
        }
       
    }
}

using System.Data;
using Microsoft.Data.SqlClient;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace LivePostSalesWorker.Data;

public interface ISyncRepository
{
    Task<int> UpdateInvoiceDetailsAsync(CancellationToken cancellationToken);
    Task<int> UpdateSalesTransAsync(CancellationToken cancellationToken);
    Task<int> UpdatePeriodTransAsync(CancellationToken cancellationToken);
}

public class SyncRepository : ISyncRepository
{
    private readonly string _connectionString;
    private readonly ILogger<SyncRepository> _logger;

    public SyncRepository(IConfiguration configuration, ILogger<SyncRepository> logger)
    {
        _connectionString = configuration.GetConnectionString("LivePostDB") 
            ?? throw new InvalidOperationException("LivePostDB Connection String is missing.");
        _logger = logger;
    }

    private async Task<SqlConnection> GetConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    public async Task<int> UpdateInvoiceDetailsAsync(CancellationToken cancellationToken)
    {
        using var connection = await GetConnectionAsync(cancellationToken);
        
        string sql = @"
            UPDATE D 
            SET D.VendorID = P.VendorID, 
                D.DeptId = P.DepartmentID, 
                D.ItemClass = P.ItemClass, 
                D.Status = 'C' 
            FROM dbo.tblInvoices I 
            INNER JOIN dbo.tblInvoiceDetails D ON I.InvoiceID = D.InvoiceID 
            INNER JOIN dbo.tblProducts P ON D.ProductCode = P.ProductCode 
            WHERE I.Post = 0";

        var rowsAffected = await connection.ExecuteAsync(new CommandDefinition(sql, cancellationToken: cancellationToken));
        return rowsAffected;
    }

    public async Task<int> UpdateSalesTransAsync(CancellationToken cancellationToken)
    {
        using var connection = await GetConnectionAsync(cancellationToken);
        
        // 1. Fetch first unposted invoice
        string fetchSql = "SELECT TOP 1 InvoiceDate, InvoiceID, InvoiceNo FROM tblInvoices WHERE Post = 0 ORDER BY InvoiceDate";
        var invoice = await connection.QueryFirstOrDefaultAsync<InvoiceRecord>(new CommandDefinition(fetchSql, cancellationToken: cancellationToken));

        if (invoice == null)
        {
            return 0; // No invoices to post
        }

        // Simplistic period calc: using months since 1/1/2019 like original VB6 
        int periodId = GetPeriodByDate(new DateTime(2019, 1, 1), invoice.InvoiceDate);
        int pOk = periodId > 0 ? 1 : 0;
        
        using var transaction = connection.BeginTransaction();
        try
        {
            string insertSql = @"
                INSERT INTO tblSalesTrans (
                    ProductCode, Quantity, Sales, Cost, UnitsSold, RetailYn, Description, 
                    DepartmentID, ItemClass, VendorID, IsTaxable, PcExempt, Status, 
                    POk, InvoiceDate, InvoiceID, PeriodID, SCost)
                SELECT 
                    ProductCode, 
                    Quantity, 
                    (PricePerUnit * Quantity) AS Sales, 
                    CASE WHEN Quantity = 0 THEN 0 ELSE (CostPerUnit / Quantity) END AS Cost, 
                    Quantity AS UnitsSold, 
                    RetailYn, 
                    Description, 
                    DeptId AS DepartmentID, 
                    ItemClass, 
                    VendorID, 
                    CASE WHEN VatPerUnit > 0 THEN 1 ELSE 0 END AS IsTaxable, 
                    PcExempt, 
                    'Active' AS Status, 
                    @POk AS POk, 
                    @InvoiceDate AS InvoiceDate, 
                    @InvoiceID AS InvoiceID, 
                    @PeriodID AS PeriodID, 
                    CostPerUnit AS SCost 
                FROM tblInvoiceDetails 
                WHERE InvoiceID = @InvoiceID";

            var insertParams = new {
                POk = pOk,
                InvoiceDate = invoice.InvoiceDate.ToString("yyyy-MM-dd"),
                InvoiceID = invoice.InvoiceID,
                PeriodID = periodId
            };

            int rowsInserted = await connection.ExecuteAsync(new CommandDefinition(insertSql, insertParams, transaction: transaction, cancellationToken: cancellationToken));

            // Mark invoice as posted
            string updateSql = "UPDATE tblInvoices SET Post = 1 WHERE InvoiceID = @InvoiceID";
            await connection.ExecuteAsync(new CommandDefinition(updateSql, new { InvoiceID = invoice.InvoiceID }, transaction: transaction, cancellationToken: cancellationToken));

            transaction.Commit();
            return rowsInserted;
        }
        catch (Exception ex)
        {
            transaction.Rollback();
            // Original code inserted into tblPeriodErrLog
            try
            {
                string logErrSql = @"
                    INSERT INTO tblPeriodErrLog (ErrorDate, ErrorSource, ErrorDescription, InvoiceID, PeriodID) 
                    VALUES (@ErrorDate, 'UpdateSalesTrans', @ErrorDesc, @InvoiceID, @PeriodID)";
                await connection.ExecuteAsync(logErrSql, new {
                    ErrorDate = DateTime.Now,
                    ErrorDesc = ex.Message,
                    InvoiceID = invoice.InvoiceID,
                    PeriodID = periodId
                });
            }
            catch (Exception)
            {
                // Fallback catch
            }
            throw; // Rethrow to let Worker log it properly
        }
    }

    public async Task<int> UpdatePeriodTransAsync(CancellationToken cancellationToken)
    {
        using var connection = await GetConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();
        try
        {
            string updateSql = @"
                UPDATE t 
                SET t.UnitsSold = t.UnitsSold + sub.SumUS, 
                    t.Sales = t.Sales + sub.SumS, 
                    t.Cost = t.Cost + sub.SumSC, 
                    t.uCost = sub.SumC 
                FROM tblPeriodTrans t 
                INNER JOIN (SELECT PeriodID, ProductCode, 
                                   SUM(UnitsSold) AS SumUS, 
                                   SUM(Sales) AS SumS, 
                                   SUM(Cost) AS SumC, 
                                   SUM(SCost) AS SumSC 
                            FROM tblSalesTrans WHERE Post = 0 
                            GROUP BY PeriodID, ProductCode) AS sub 
                ON t.PeriodID = sub.PeriodID AND t.ProductCode = sub.ProductCode";

            int updatedRows = await connection.ExecuteAsync(new CommandDefinition(updateSql, transaction: transaction, cancellationToken: cancellationToken));

            string insertSql = @"
                INSERT INTO tblPeriodTrans (PeriodID, ProductCode, UnitsSold, Sales, uCost, UnitRecv, Cost, StoreQoh, Post) 
                SELECT sub.PeriodID, sub.ProductCode, sub.SumUS, sub.SumS, sub.SumC, 0, sub.SumSC, 0, 0 
                FROM (SELECT PeriodID, ProductCode, 
                             SUM(UnitsSold) AS SumUS, 
                             SUM(Sales) AS SumS, 
                             SUM(Cost) AS SumC, 
                             SUM(SCost) AS SumSC 
                      FROM tblSalesTrans WHERE Post = 0 
                      GROUP BY PeriodID, ProductCode) AS sub 
                WHERE NOT EXISTS (SELECT 1 FROM tblPeriodTrans 
                                  WHERE tblPeriodTrans.PeriodID = sub.PeriodID 
                                  AND tblPeriodTrans.ProductCode = sub.ProductCode)";

            int insertedRows = await connection.ExecuteAsync(new CommandDefinition(insertSql, transaction: transaction, cancellationToken: cancellationToken));

            string markPostedSql = "UPDATE tblSalesTrans SET Post = 1 WHERE Post = 0";
            await connection.ExecuteAsync(new CommandDefinition(markPostedSql, transaction: transaction, cancellationToken: cancellationToken));

            transaction.Commit();
            return updatedRows + insertedRows;
        }
        catch (Exception ex)
        {
            transaction.Rollback();
            try
            {
                string logErrSql = @"
                    INSERT INTO tblPeriodErrLog (ErrorDate, ErrorSource, ErrorDescription, InvoiceID, PeriodID) 
                    VALUES (@ErrorDate, 'UpdatePeriodTrans', @ErrorDesc, 0, 0)";
                await connection.ExecuteAsync(logErrSql, new {
                    ErrorDate = DateTime.Now,
                    ErrorDesc = ex.Message
                });
            }
            catch { }
            throw;
        }
    }

    private int GetPeriodByDate(DateTime periodStart, DateTime targetDate)
    {
        int yrDiff = targetDate.Year - periodStart.Year;
        return (yrDiff * 12) + (targetDate.Month - periodStart.Month) + 1;
    }

    private class InvoiceRecord
    {
        public DateTime InvoiceDate { get; set; }
        public int InvoiceID { get; set; }
        public string InvoiceNo { get; set; } = string.Empty;
    }
}

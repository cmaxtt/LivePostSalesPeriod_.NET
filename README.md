# LivePostSalesWorker - .NET Migration

A high-performance Windows background synchronization utility, migrated from a legacy Visual Basic 6 (VB6) application to modern C# .NET 8. This tool automates the consolidation and posting of sales transactions into a SQL Server database, providing real-time data sync for retail and POS systems.

## 🚀 Overview

The **LivePostSalesWorker** serves as a bridge for retail data management, ensuring that invoice details, sales transactions, and period-based metrics are consistently synchronized across your database. 

It replaces the original VB6-based `TaskMonitor` utility with a more robust, asynchronous, and scalable architecture while maintaining the familiar "System Tray" user experience.

## ✨ Key Features

- **Modern C# .NET 8 Core**: Fully asynchronous synchronization loop using `Dapper` for low-latency SQL operations.
- **Improved Performance**: Efficiently handles bulk updates (e.g., 50k+ records) without blocking the user interface.
- **System Tray Integration**: Minimizes to the taskbar tray for persistent, non-intrusive background operation.
- **Dynamic Configuration**: Adjustable sync intervals (1, 5, 10, 20, 30, or 60 seconds) directly from the UI.
- **Settings Persistence**: User-selected intervals and connection strings are automatically saved to `appsettings.json`.
- **Robust Error Handling**: Comprehensive logging to both the console and Windows Event Log, preventing unattended hangs common in legacy UI apps.

## 🛠️ Configuration

The application is configured via `appsettings.json`. You can modify the database connection and synchronization parameters without recompiling the code.

```json
{
  "ConnectionStrings": {
    "LivePostDB": "Server=YOUR_SERVER;Database=PVSQLDBN;Trusted_Connection=True;TrustServerCertificate=True;"
  },
  "SyncSettings": {
    "SyncIntervalSeconds": 60
  }
}
```

## 📝 Prerequisites

- [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- SQL Server (with the `PVSQLDBN` database and relevant tables like `tblInvoices`, `tblSalesTrans`, etc.)

## 🏃 Getting Started

### To build and run from source:
1. Clone the repository.
2. Initialize the environment:
   ```bash
   dotnet restore
   ```
3. Run the application:
   ```bash
   dotnet run
   ```

### To use the published executable:
1. Navigate to the `Publish/` folder.
2. Open `LivePostSalesWorker.exe`.
3. Select your desired interval from **Settings -> Sync Interval**.
4. Click **Start Sync**.

## 🏗️ Architecture

- **`MainForm.cs`**: The primary WinForms UI handling user controls and the System Tray lifecycle.
- **`SyncRepository.cs`**: Encapsulates all SQL logic, including transaction-based multi-step postings.
- **`appsettings.json`**: Externalized configuration for easy deployment and environment management.

---
*Developed as a modernization project of legacy POS infrastructure.*

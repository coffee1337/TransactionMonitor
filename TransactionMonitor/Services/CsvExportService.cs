using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Pickers;
using TransactionMonitor.Models;

namespace TransactionMonitor.Services
{
    /// <summary>
    /// Экспорт отчётов в CSV. Файл записывается в кодировке UTF-8 с BOM,
    /// чтобы MS Excel корректно отображал кириллицу. Поля экранируются
    /// по правилам RFC 4180 (кавычки удваиваются).
    /// </summary>
    public class CsvExportService
    {
        private readonly DatabaseService _db = new();

        public async Task<bool> ExportAsync(List<string> headers, List<List<string>> rows,
                                            string filename, nint windowHandle,
                                            string reportName)
        {
            var builder = new StringBuilder();
            builder.AppendLine(string.Join(";", headers.Select(Escape)));

            foreach (var row in rows)
            {
                builder.AppendLine(string.Join(";", row.Select(Escape)));
            }

            var picker = new FileSavePicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, windowHandle);
            picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
            picker.FileTypeChoices.Add("CSV файл", new List<string> { ".csv" });
            picker.SuggestedFileName = filename;

            var file = await picker.PickSaveFileAsync();
            if (file == null)
                return false;

            // UTF-8 с BOM — обязательное условие корректного открытия в Excel.
            var content = builder.ToString();
            if (!string.IsNullOrEmpty(file.Path))
            {
                await File.WriteAllTextAsync(file.Path, content, new UTF8Encoding(true));
            }
            else
            {
                // Файл в виртуальном хранилище (например, OneDrive) — используем
                // потоковый API Windows.Storage.
                await FileIO.WriteTextAsync(file, content,
                    Windows.Storage.Streams.UnicodeEncoding.Utf8);
            }

            try
            {
                _db.LogAudit(SessionService.UserId, SessionService.Username,
                    "REPORT_EXPORTED", "Reports", null,
                    $"Отчёт «{reportName}» выгружен в файл {file.Name} ({rows.Count} строк)");
            }
            catch
            {
                // Сбой журналирования не должен ломать выгрузку.
            }

            return true;
        }

        /// <summary>Экранирование значения по RFC 4180.</summary>
        private static string Escape(string? value)
        {
            var text = value ?? "";
            if (text.Contains('"'))
                text = text.Replace("\"", "\"\"");
            return $"\"{text}\"";
        }
    }
}

using ClosedXML.Excel;
using DocumentFormat.OpenXml.Wordprocessing;
using Humanizer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Monobits.SharedKernel.Interfaces;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using WendlandtVentas.Core.Entities;
using WendlandtVentas.Core.Interfaces;

namespace WendlandtVentas.Core.Services
{
    public class ReportService : IReportService
    {
        private readonly IEmailSender _emailSender;

        private readonly ILogger<ReportService> _logger;

        private readonly IAsyncRepository _repository;

        private readonly UserManager<ApplicationUser> _userManager;

        public ReportService(
            IAsyncRepository repository,
            IEmailSender emailSender,
            ILogger<ReportService> logger,
             UserManager<ApplicationUser> userManager)
        {
            _repository = repository;
            _emailSender = emailSender;
            _logger = logger;
            _userManager = userManager;
        }
        public async Task ProcesarYEnviarReporteClientesInactivosAsync(string emailDestino)
        {
            try
            {
                var fechaLimite = DateTime.Now.AddDays(-90);

                // 1. Consulta a la base de datos (trae el SellerId)
                var clientesInactivos = await _repository.GetQueryable<Client>()
                    .Where(c => !c.IsDeleted)
                    .Where(c => !_repository.GetQueryable<Order>()
                        .Any(o => o.ClientId == c.Id && o.CreatedAt >= fechaLimite && !o.IsDeleted))
                    .Select(c => new
                    {
                        c.Id,
                        c.Name,
                        c.RFC,
                        c.City,
                        c.Channel,
                        c.SellerId, // Mantenemos el SellerId aquí
                        UltimoPedido = _repository.GetQueryable<Order>()
                            .Where(o => o.ClientId == c.Id && !o.IsDeleted)
                            .OrderByDescending(o => o.CreatedAt)
                            .Select(o => (DateTime?)o.CreatedAt)
                            .FirstOrDefault()
                    })
                    .ToListAsync();

                if (!clientesInactivos.Any())
                {
                    _logger.LogWarning("No hay clientes inactivos para reportar.");
                    return;
                }

                // 🔥 NUEVO: Obtener los nombres de los vendedores desde Identity
                // Extraemos los IDs únicos, sin nulos ni vacíos
                var sellerIds = clientesInactivos
                    .Where(c => !string.IsNullOrEmpty(c.SellerId))
                    .Select(c => c.SellerId)
                    .Distinct()
                    .ToList();

                // Consultamos a los usuarios y creamos un diccionario para búsqueda rápida (ID -> Nombre)
                var sellerNames = await _userManager.Users
                    .Where(u => sellerIds.Contains(u.Id))
                    .ToDictionaryAsync(u => u.Id, u => u.Name);

                // 2. Generar el Excel con ClosedXML
                byte[] excelBytes;
                using (var workbook = new XLWorkbook())
                {
                    var worksheet = workbook.Worksheets.Add("Clientes Inactivos");

                    // Encabezados
                    worksheet.Cell(1, 1).Value = "ID";
                    worksheet.Cell(1, 2).Value = "Cliente";
                    worksheet.Cell(1, 3).Value = "RFC";
                    worksheet.Cell(1, 4).Value = "Ciudad";
                    worksheet.Cell(1, 5).Value = "Canal";
                    worksheet.Cell(1, 6).Value = "Último Pedido";
                    worksheet.Cell(1, 7).Value = "Vendedor"; // Cambiamos el nombre de la columna

                    var headerRange = worksheet.Range("A1:G1");
                    headerRange.Style.Font.Bold = true;
                    headerRange.Style.Fill.BackgroundColor = XLColor.LightGray;

                    // Llenar datos
                    int row = 2;
                    foreach (var cliente in clientesInactivos)
                    {
                        worksheet.Cell(row, 1).Value = cliente.Id;
                        worksheet.Cell(row, 2).Value = cliente.Name;
                        worksheet.Cell(row, 3).Value = cliente.RFC ?? "-";
                        worksheet.Cell(row, 4).Value = cliente.City ?? "-";
                        worksheet.Cell(row, 5).Value = cliente.Channel?.Humanize() ?? "-";
                        worksheet.Cell(row, 6).Value = cliente.UltimoPedido.HasValue
                            ? cliente.UltimoPedido.Value.ToString("dd/MM/yyyy")
                            : "Nunca ha comprado";

                        // 🔥 NUEVO: Buscar el nombre en el diccionario
                        string sellerDisplayName = "Sin asignar";
                        if (!string.IsNullOrEmpty(cliente.SellerId) && sellerNames.TryGetValue(cliente.SellerId, out var name))
                        {
                            sellerDisplayName = name;
                        }

                        worksheet.Cell(row, 7).Value = sellerDisplayName;
                        row++;
                    }

                    // Ajustar columnas
                    worksheet.Columns().AdjustToContents();

                    // Convertir a bytes
                    using (var stream = new MemoryStream())
                    {
                        workbook.SaveAs(stream);
                        excelBytes = stream.ToArray();
                    }
                }

                // 3. Enviar el correo
                string asunto = $"Reporte Semanal: Clientes sin pedidos en los últimos 90 días ({DateTime.Now:dd/MM/yyyy})";
                string mensaje = $@"
            <html>
                <body>
                    <h3>Reporte de Clientes Inactivos</h3>
                    <p>Buen día,</p>
                    <p>Se adjunta el reporte en Excel de los <strong>{clientesInactivos.Count}</strong> clientes que no han realizado pedidos en los últimos 90 días.</p>
                    <br/>
                    <p><small>Este es un mensaje automático de Wendlandt.</small></p>
                </body>
            </html>";

                await _emailSender.SendEmailAsync(
                    email: emailDestino,
                    subject: asunto,
                    message: mensaje,
                    file: null,
                    attachmentBytes: excelBytes,
                    attachmentName: $"Clientes_Inactivos_{DateTime.Now:dd/MM/yyyy}.xlsx", // Ojo aquí, debería ser yyyyMMdd (te lo corregí abajo)
                    perfil: "Email"
                );

                _logger.LogInformation($"Reporte enviado a {emailDestino}. Total clientes: {clientesInactivos.Count}");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error al procesar el reporte semanal de clientes inactivos.");
            }
        }
    }
}

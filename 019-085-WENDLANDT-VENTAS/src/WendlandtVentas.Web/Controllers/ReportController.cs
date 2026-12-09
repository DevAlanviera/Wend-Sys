using ClosedXML.Excel;
using Humanizer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Logging;
using Microsoft.OpenApi.Extensions;
using Monobits.SharedKernel.Interfaces;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using WendlandtVentas.Core.Entities;
using WendlandtVentas.Core.Entities.Enums;
using WendlandtVentas.Core.Interfaces;
using WendlandtVentas.Core.Models.OrderViewModels;
using WendlandtVentas.Web.Extensions;
using WendlandtVentas.Web.Models.ReportViewModels;

namespace WendlandtVentas.Web.Controllers
{
    [Authorize(Roles = "Administrator, AdministratorCommercial, Storekeeper ,Billing, BillingAssistant, Sales")]
    public class ReportController : Controller
    {
        private readonly ILogger<NotificationController> _logger;
        private readonly IOrderService _orderService;
        private readonly IAsyncRepository _repository;
        private readonly UserManager<ApplicationUser> _userManager;

        public ReportController(ILogger<NotificationController> logger,
            IAsyncRepository repository,
            IOrderService orderService,
            UserManager<ApplicationUser> userManager)
        {
            _logger = logger;
            _repository = repository;
            _orderService = orderService;
            _userManager = userManager;
        }

        public async Task<IActionResult> Index(FilterViewModel filter)
        {
            var orderTypes = Enum.GetValues(typeof(OrderType)).Cast<OrderType>().AsEnumerable();
            var orderStatus = Enum.GetValues(typeof(OrderStatus)).Cast<OrderStatus>().AsEnumerable();
            var products = await _repository.ListAllAsync<Product>();
            var presentations = await _repository.ListAllExistingAsync<Presentation>();
            var states = await _repository.ListAllExistingAsync<State>();
            var clients = await _repository.ListAllExistingAsync<Client>();
            var cities = clients.Select(d => d.City).Distinct();
            var users = _userManager.Users;

            if (filter.StateId.Any())
                clients = clients.Where(c => filter.StateId.Any(s => s == c.StateId)).ToList();

            filter.FilterDate = filter.FilterDate;
            filter.OrderStatusAll = new SelectList(orderStatus.Select(x => new { Value = x, Text = x.Humanize() }), "Value", "Text");
            filter.OrderTypeAll = new SelectList(orderTypes.Select(x => new { Value = x, Text = x.Humanize() }), "Value", "Text");
            filter.Products = new SelectList(products.Select(x => new { Value = x.Id, Text = x.IsDeleted? $"{x.Name} (Borrado)" : x.Name }), "Value", "Text");
            filter.Presentations = new SelectList(presentations.Select(x => new { Value = x.Id, Text = $"{x.Name} {x.Liters} lts" }), "Value", "Text");
            filter.StatesAll = new SelectList(states.OrderBy(s => s.Name).Select(x => new { Value = x.Id, Text = x.Name }), "Value", "Text");
            filter.Clients = new SelectList(clients.Select(x => new { Value = x.Id, Text = x.Name }), "Value", "Text");
            filter.Users = new SelectList(users.Select(x => new { Value = x.Id, Text = x.Name }), "Value", "Text");
            filter.CityAll = new SelectList(cities.Select(x => new { Value = x, Text = x }), "Value", "Text");
            
            var data = await GetDataAsync(filter);
            ViewBag.DataSource = data;

            return View(filter);
        }

        public async Task<List<PivotDataOrderModel>> GetDataAsync(FilterViewModel filter)
        {
            if (string.IsNullOrEmpty(filter.DateStart) && string.IsNullOrEmpty(filter.DateEnd))
            {
                var currentDate = DateTime.Now;
                filter.DateEnd = currentDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
                filter.DateStart = currentDate.AddDays(-7).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            }

            var filteredOrders = await _orderService.FilterValues(filter);

            // NUEVO FILTRO: Excluir órdenes con clasificación 3 directamente en las órdenes
            var ordersToProcess = filteredOrders.Where(o => o.OrderClassification != 3).ToList();

            var products = ordersToProcess.SelectMany(c => c.OrderProducts).Distinct().ToList();

            if (filter.ProductId.Any())
            {
                products = products.Where(c => filter.ProductId.Any(d => c.ProductPresentation.ProductId.Equals(d))).ToList();
            }

            if (filter.PresentationId.Any())
            {
                products = products.Where(c => filter.PresentationId.Any(d => c.ProductPresentationId.Equals(d))).ToList();
            }

            var users = _userManager.Users.ToDictionary(c => c.Id, c => c.Name);

            // 🔥 Definir la fecha de corte
            var fechaCorte = new DateTime(2025, 12, 1);

            var pivotDataOrders = products.Select(c =>
            {
                var qty = c.Order.Type == OrderType.Return ? -c.Quantity : c.Quantity;

                var price = c.Price != 0 ? c.Price : c.ProductPresentation.Price;
                var totalProduct = !c.IsPresent ? qty * price : 0;
                if (c.Order.Type == OrderType.Invoice)
                    if (totalProduct > 0)
                    {
                        var baseAmount = totalProduct / 1.265M;
                        var ieps = baseAmount * 0.265M;
                        var iva = (baseAmount + ieps) * 0.16M;
                        totalProduct = baseAmount + ieps + iva;
                    }

                // 🔥 Lógica de Fecha de Reporte (Histórico vs Nuevo)
                DateTime fechaReporte;

                if (c.Order.CreatedAt >= fechaCorte && c.Order.DeliveryDate > DateTime.MinValue)
                {
                    fechaReporte = c.Order.DeliveryDate;
                }
                else
                {
                    fechaReporte = c.CreatedAt;
                }

                // 🔥 NUEVO: Obtener el nombre del usuario (Creador del pedido) de forma segura
                string userName = "Usuario eliminado";
                if (users.TryGetValue(c.Order.UserId, out var uName))
                {
                    userName = uName;
                }

                // 🔥 NUEVO: Obtener el nombre del vendedor (Asignado al cliente) de forma segura
                string sellerName = "Sin asignar";
                var sellerId = c.Order.Client?.SellerId;
                if (!string.IsNullOrEmpty(sellerId) && users.TryGetValue(sellerId, out var sName))
                {
                    sellerName = sName;
                }

                return new PivotDataOrderModel
                {
                    OrderId = c.OrderId,
                    Order = $"Pedido {c.OrderId}",
                    Client = c.Order.Client.Name,
                    Channel = c.Order?.Client?.Channel != null ? c.Order.Client.Channel.GetDisplayName() : "Desconocido",
                    State = c.Order.Client.State == null ? "Ninguno" : c.Order.Client.State.Name,
                    City = string.IsNullOrEmpty(c.Order.Client.City) ? "Ninguna" : c.Order.Client.City,
                    ProductId = c.ProductPresentation.ProductId,
                    Product = c.ProductPresentation.Product.Name,
                    Quantity = qty,
                    TotalProduct = totalProduct,
                    Type = c.Order.Type.Humanize(),
                    PresentationId = c.ProductPresentation.PresentationId,
                    Presentation = c.ProductPresentation.Presentation.Name,

                    // Fecha calculada
                    CreationDate = $"{fechaReporte.AddHours(-8):dd MMM yyyy}",
                    Month = fechaReporte.AddHours(-8).Month,

                    // 🔥 NUEVO: Asignamos los nombres calculados
                    User = userName,
                    Seller = sellerName,

                    Liters = c.ProductPresentation.Presentation.Liters * qty,
                    LitersPresentation = c.ProductPresentation.Presentation.Liters
                };
            }).ToList();

            pivotDataOrders = pivotDataOrders
            .GroupBy(x => x.Channel)
            .OrderByDescending(g => g.Sum(x => x.Liters))
            .SelectMany(g => g)
            .ToList();

            return pivotDataOrders;
        }


        [HttpGet]
        public async Task<IActionResult> ExportarExcel(FilterViewModel filter)
        {
            // 1. Reutilizamos tu método existente para obtener los datos
            var data = await GetDataAsync(filter);

            // 2. 🔥 ORDENAMOS DE MAYOR A MENOR POR LITROS
            var dataOrdenada = data.OrderByDescending(x => x.Liters).ToList();

            // 3. Creamos el Excel con ClosedXML
            using (var workbook = new XLWorkbook())
            {
                var worksheet = workbook.Worksheets.Add("Reporte Desplazamientos");

                // Encabezados
                worksheet.Cell(1, 1).Value = "Canal/Ciudad";
                worksheet.Cell(1, 2).Value = "Mes";
                worksheet.Cell(1, 3).Value = "Litros";

                // Estilo a los encabezados
                var headerRange = worksheet.Range("A1:C1");
                headerRange.Style.Font.Bold = true;
                headerRange.Style.Fill.BackgroundColor = XLColor.LightGray;

                // Datos
                int row = 2;
                foreach (var item in dataOrdenada)
                {
                    worksheet.Cell(row, 1).Value = item.Channel; // Si usas ciudad, cambia a item.City
                    worksheet.Cell(row, 2).Value = item.Month;
                    worksheet.Cell(row, 3).Value = item.Liters;
                    row++;
                }

                // Ajustar tamaño de columnas
                worksheet.Columns().AdjustToContents();

                // 4. Retornar el archivo
                using (var stream = new MemoryStream())
                {
                    workbook.SaveAs(stream);
                    var content = stream.ToArray();
                    return File(
                        content,
                        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                        $"ReporteDesplazamientos_{DateTime.Now:yyyyMMdd}.xlsx"
                    );
                }
            }
        }
    }
}
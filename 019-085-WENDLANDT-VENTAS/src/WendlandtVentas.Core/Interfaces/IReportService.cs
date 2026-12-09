using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;

namespace WendlandtVentas.Core.Interfaces
{
    public interface IReportService
    {
        // Método para el reporte de clientes inactivos
        Task ProcesarYEnviarReporteClientesInactivosAsync(string emailDestino);

        // Aquí puedes agregar más métodos a futuro, por ejemplo:
        // Task<byte[]> GenerarExcelClientesInactivosAsync();
    }
}

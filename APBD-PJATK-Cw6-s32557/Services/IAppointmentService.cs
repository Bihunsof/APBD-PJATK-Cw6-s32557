using ClinicAdoNetApi.DTOs;

namespace ClinicAdoNetApi.Services;

public interface IAppointmentService
{
    Task<IEnumerable<AppointmentListDto>> GetAppointmentsAsync(string? status, string? patientLastName);
    Task<AppointmentDetailsDto?> GetAppointmentByIdAsync(int idAppointment);
    Task<AppointmentDetailsDto> CreateAppointmentAsync(CreateAppointmentRequestDto request);
    Task<AppointmentDetailsDto?> UpdateAppointmentAsync(int idAppointment, UpdateAppointmentRequestDto request);
    Task<bool> DeleteAppointmentAsync(int idAppointment);
}
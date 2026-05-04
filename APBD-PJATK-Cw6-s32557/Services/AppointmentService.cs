using System.Data;
using ClinicAdoNetApi.DTOs;
using ClinicAdoNetApi.Exceptions;
using Microsoft.Data.SqlClient;

namespace ClinicAdoNetApi.Services;

public class AppointmentService : IAppointmentService
{
    private readonly string _connectionString;

    private static readonly HashSet<string> AllowedStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Scheduled",
        "Completed",
        "Cancelled"
    };

    public AppointmentService(IConfiguration configuration)
    {
        _connectionString = configuration.GetConnectionString("DefaultConnection")
                            ?? throw new InvalidOperationException("Connection string DefaultConnection not found.");
    }

    public async Task<IEnumerable<AppointmentListDto>> GetAppointmentsAsync(string? status, string? patientLastName)
    {
        var result = new List<AppointmentListDto>();

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        await using var command = new SqlCommand("""
            SELECT
                a.IdAppointment,
                a.AppointmentDate,
                a.Status,
                a.Reason,
                p.FirstName + ' ' + p.LastName AS PatientFullName,
                p.Email AS PatientEmail
            FROM dbo.Appointments a
            JOIN dbo.Patients p ON p.IdPatient = a.IdPatient
            WHERE (@Status IS NULL OR a.Status = @Status)
              AND (@PatientLastName IS NULL OR p.LastName = @PatientLastName)
            ORDER BY a.AppointmentDate;
            """, connection);

        command.Parameters.Add("@Status", SqlDbType.NVarChar, 30).Value =
            string.IsNullOrWhiteSpace(status) ? DBNull.Value : status;

        command.Parameters.Add("@PatientLastName", SqlDbType.NVarChar, 80).Value =
            string.IsNullOrWhiteSpace(patientLastName) ? DBNull.Value : patientLastName;

        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            result.Add(new AppointmentListDto
            {
                IdAppointment = reader.GetInt32(reader.GetOrdinal("IdAppointment")),
                AppointmentDate = reader.GetDateTime(reader.GetOrdinal("AppointmentDate")),
                Status = reader.GetString(reader.GetOrdinal("Status")),
                Reason = reader.GetString(reader.GetOrdinal("Reason")),
                PatientFullName = reader.GetString(reader.GetOrdinal("PatientFullName")),
                PatientEmail = reader.GetString(reader.GetOrdinal("PatientEmail"))
            });
        }

        return result;
    }

    public async Task<AppointmentDetailsDto?> GetAppointmentByIdAsync(int idAppointment)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        return await GetAppointmentByIdAsync(idAppointment, connection);
    }

    public async Task<AppointmentDetailsDto> CreateAppointmentAsync(CreateAppointmentRequestDto request)
    {
        ValidateCreateRequest(request);

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        if (!await PatientExistsAndIsActiveAsync(request.IdPatient, connection))
            throw new ApiException("Patient does not exist or is not active.", StatusCodes.Status400BadRequest);

        if (!await DoctorExistsAndIsActiveAsync(request.IdDoctor, connection))
            throw new ApiException("Doctor does not exist or is not active.", StatusCodes.Status400BadRequest);

        if (await DoctorHasScheduledConflictAsync(request.IdDoctor, request.AppointmentDate, null, connection))
            throw new ApiException("Doctor already has a scheduled appointment at this time.", StatusCodes.Status409Conflict);

        await using var command = new SqlCommand("""
            INSERT INTO dbo.Appointments
                (IdPatient, IdDoctor, AppointmentDate, Status, Reason)
            OUTPUT INSERTED.IdAppointment
            VALUES
                (@IdPatient, @IdDoctor, @AppointmentDate, 'Scheduled', @Reason);
            """, connection);

        command.Parameters.Add("@IdPatient", SqlDbType.Int).Value = request.IdPatient;
        command.Parameters.Add("@IdDoctor", SqlDbType.Int).Value = request.IdDoctor;
        command.Parameters.Add("@AppointmentDate", SqlDbType.DateTime2).Value = request.AppointmentDate;
        command.Parameters.Add("@Reason", SqlDbType.NVarChar, 250).Value = request.Reason.Trim();

        var newId = (int)await command.ExecuteScalarAsync();

        var created = await GetAppointmentByIdAsync(newId, connection);

        return created!;
    }

    public async Task<AppointmentDetailsDto?> UpdateAppointmentAsync(int idAppointment, UpdateAppointmentRequestDto request)
    {
        ValidateUpdateRequest(request);

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        var currentAppointment = await GetAppointmentStateAsync(idAppointment, connection);

        if (currentAppointment is null)
            return null;

        if (!await PatientExistsAndIsActiveAsync(request.IdPatient, connection))
            throw new ApiException("Patient does not exist or is not active.", StatusCodes.Status400BadRequest);

        if (!await DoctorExistsAndIsActiveAsync(request.IdDoctor, connection))
            throw new ApiException("Doctor does not exist or is not active.", StatusCodes.Status400BadRequest);

        if (currentAppointment.Status.Equals("Completed", StringComparison.OrdinalIgnoreCase)
            && currentAppointment.AppointmentDate != request.AppointmentDate)
        {
            throw new ApiException("Completed appointment date cannot be changed.", StatusCodes.Status409Conflict);
        }

        if (request.Status.Equals("Scheduled", StringComparison.OrdinalIgnoreCase)
            && await DoctorHasScheduledConflictAsync(request.IdDoctor, request.AppointmentDate, idAppointment, connection))
        {
            throw new ApiException("Doctor already has a scheduled appointment at this time.", StatusCodes.Status409Conflict);
        }

        await using var command = new SqlCommand("""
            UPDATE dbo.Appointments
            SET
                IdPatient = @IdPatient,
                IdDoctor = @IdDoctor,
                AppointmentDate = @AppointmentDate,
                Status = @Status,
                Reason = @Reason,
                InternalNotes = @InternalNotes
            WHERE IdAppointment = @IdAppointment;
            """, connection);

        command.Parameters.Add("@IdAppointment", SqlDbType.Int).Value = idAppointment;
        command.Parameters.Add("@IdPatient", SqlDbType.Int).Value = request.IdPatient;
        command.Parameters.Add("@IdDoctor", SqlDbType.Int).Value = request.IdDoctor;
        command.Parameters.Add("@AppointmentDate", SqlDbType.DateTime2).Value = request.AppointmentDate;
        command.Parameters.Add("@Status", SqlDbType.NVarChar, 30).Value = NormalizeStatus(request.Status);
        command.Parameters.Add("@Reason", SqlDbType.NVarChar, 250).Value = request.Reason.Trim();

        command.Parameters.Add("@InternalNotes", SqlDbType.NVarChar, 500).Value =
            string.IsNullOrWhiteSpace(request.InternalNotes)
                ? DBNull.Value
                : request.InternalNotes.Trim();

        await command.ExecuteNonQueryAsync();

        return await GetAppointmentByIdAsync(idAppointment, connection);
    }

    public async Task<bool> DeleteAppointmentAsync(int idAppointment)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        var currentAppointment = await GetAppointmentStateAsync(idAppointment, connection);

        if (currentAppointment is null)
            return false;

        if (currentAppointment.Status.Equals("Completed", StringComparison.OrdinalIgnoreCase))
            throw new ApiException("Completed appointment cannot be deleted.", StatusCodes.Status409Conflict);

        await using var command = new SqlCommand("""
            DELETE FROM dbo.Appointments
            WHERE IdAppointment = @IdAppointment;
            """, connection);

        command.Parameters.Add("@IdAppointment", SqlDbType.Int).Value = idAppointment;

        await command.ExecuteNonQueryAsync();

        return true;
    }

    private static void ValidateCreateRequest(CreateAppointmentRequestDto request)
    {
        if (request.IdPatient <= 0)
            throw new ApiException("IdPatient must be greater than 0.", StatusCodes.Status400BadRequest);

        if (request.IdDoctor <= 0)
            throw new ApiException("IdDoctor must be greater than 0.", StatusCodes.Status400BadRequest);

        if (request.AppointmentDate <= DateTime.Now)
            throw new ApiException("Appointment date cannot be in the past.", StatusCodes.Status400BadRequest);

        if (string.IsNullOrWhiteSpace(request.Reason))
            throw new ApiException("Reason cannot be empty.", StatusCodes.Status400BadRequest);

        if (request.Reason.Length > 250)
            throw new ApiException("Reason cannot be longer than 250 characters.", StatusCodes.Status400BadRequest);
    }

    private static void ValidateUpdateRequest(UpdateAppointmentRequestDto request)
    {
        if (request.IdPatient <= 0)
            throw new ApiException("IdPatient must be greater than 0.", StatusCodes.Status400BadRequest);

        if (request.IdDoctor <= 0)
            throw new ApiException("IdDoctor must be greater than 0.", StatusCodes.Status400BadRequest);

        if (!AllowedStatuses.Contains(request.Status))
            throw new ApiException("Status must be one of: Scheduled, Completed, Cancelled.", StatusCodes.Status400BadRequest);

        if (string.IsNullOrWhiteSpace(request.Reason))
            throw new ApiException("Reason cannot be empty.", StatusCodes.Status400BadRequest);

        if (request.Reason.Length > 250)
            throw new ApiException("Reason cannot be longer than 250 characters.", StatusCodes.Status400BadRequest);

        if (request.InternalNotes is { Length: > 500 })
            throw new ApiException("InternalNotes cannot be longer than 500 characters.", StatusCodes.Status400BadRequest);
    }

    private static string NormalizeStatus(string status)
    {
        return AllowedStatuses.First(s => s.Equals(status, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<AppointmentDetailsDto?> GetAppointmentByIdAsync(int idAppointment, SqlConnection connection)
    {
        await using var command = new SqlCommand("""
            SELECT
                a.IdAppointment,
                a.AppointmentDate,
                a.Status,
                a.Reason,
                a.InternalNotes,
                a.CreatedAt,

                p.IdPatient,
                p.FirstName + ' ' + p.LastName AS PatientFullName,
                p.Email AS PatientEmail,
                p.PhoneNumber AS PatientPhoneNumber,
                p.DateOfBirth AS PatientDateOfBirth,

                d.IdDoctor,
                d.FirstName + ' ' + d.LastName AS DoctorFullName,
                d.LicenseNumber AS DoctorLicenseNumber,
                s.Name AS DoctorSpecialization
            FROM dbo.Appointments a
            JOIN dbo.Patients p ON p.IdPatient = a.IdPatient
            JOIN dbo.Doctors d ON d.IdDoctor = a.IdDoctor
            JOIN dbo.Specializations s ON s.IdSpecialization = d.IdSpecialization
            WHERE a.IdAppointment = @IdAppointment;
            """, connection);

        command.Parameters.Add("@IdAppointment", SqlDbType.Int).Value = idAppointment;

        await using var reader = await command.ExecuteReaderAsync();

        if (!await reader.ReadAsync())
            return null;

        return new AppointmentDetailsDto
        {
            IdAppointment = reader.GetInt32(reader.GetOrdinal("IdAppointment")),
            AppointmentDate = reader.GetDateTime(reader.GetOrdinal("AppointmentDate")),
            Status = reader.GetString(reader.GetOrdinal("Status")),
            Reason = reader.GetString(reader.GetOrdinal("Reason")),
            InternalNotes = reader.IsDBNull(reader.GetOrdinal("InternalNotes"))
                ? null
                : reader.GetString(reader.GetOrdinal("InternalNotes")),
            CreatedAt = reader.GetDateTime(reader.GetOrdinal("CreatedAt")),

            IdPatient = reader.GetInt32(reader.GetOrdinal("IdPatient")),
            PatientFullName = reader.GetString(reader.GetOrdinal("PatientFullName")),
            PatientEmail = reader.GetString(reader.GetOrdinal("PatientEmail")),
            PatientPhoneNumber = reader.GetString(reader.GetOrdinal("PatientPhoneNumber")),
            PatientDateOfBirth = reader.GetDateTime(reader.GetOrdinal("PatientDateOfBirth")),

            IdDoctor = reader.GetInt32(reader.GetOrdinal("IdDoctor")),
            DoctorFullName = reader.GetString(reader.GetOrdinal("DoctorFullName")),
            DoctorLicenseNumber = reader.GetString(reader.GetOrdinal("DoctorLicenseNumber")),
            DoctorSpecialization = reader.GetString(reader.GetOrdinal("DoctorSpecialization"))
        };
    }

    private async Task<bool> PatientExistsAndIsActiveAsync(int idPatient, SqlConnection connection)
    {
        await using var command = new SqlCommand("""
            SELECT COUNT(1)
            FROM dbo.Patients
            WHERE IdPatient = @IdPatient
              AND IsActive = 1;
            """, connection);

        command.Parameters.Add("@IdPatient", SqlDbType.Int).Value = idPatient;

        var count = (int)await command.ExecuteScalarAsync();

        return count > 0;
    }

    private async Task<bool> DoctorExistsAndIsActiveAsync(int idDoctor, SqlConnection connection)
    {
        await using var command = new SqlCommand("""
            SELECT COUNT(1)
            FROM dbo.Doctors
            WHERE IdDoctor = @IdDoctor
              AND IsActive = 1;
            """, connection);

        command.Parameters.Add("@IdDoctor", SqlDbType.Int).Value = idDoctor;

        var count = (int)await command.ExecuteScalarAsync();

        return count > 0;
    }

    private async Task<bool> DoctorHasScheduledConflictAsync(
        int idDoctor,
        DateTime appointmentDate,
        int? excludedAppointmentId,
        SqlConnection connection)
    {
        await using var command = new SqlCommand("""
            SELECT COUNT(1)
            FROM dbo.Appointments
            WHERE IdDoctor = @IdDoctor
              AND AppointmentDate = @AppointmentDate
              AND Status = 'Scheduled'
              AND (@ExcludedAppointmentId IS NULL OR IdAppointment <> @ExcludedAppointmentId);
            """, connection);

        command.Parameters.Add("@IdDoctor", SqlDbType.Int).Value = idDoctor;
        command.Parameters.Add("@AppointmentDate", SqlDbType.DateTime2).Value = appointmentDate;
        command.Parameters.Add("@ExcludedAppointmentId", SqlDbType.Int).Value =
            excludedAppointmentId.HasValue ? excludedAppointmentId.Value : DBNull.Value;

        var count = (int)await command.ExecuteScalarAsync();

        return count > 0;
    }

    private async Task<AppointmentState?> GetAppointmentStateAsync(int idAppointment, SqlConnection connection)
    {
        await using var command = new SqlCommand("""
            SELECT Status, AppointmentDate
            FROM dbo.Appointments
            WHERE IdAppointment = @IdAppointment;
            """, connection);

        command.Parameters.Add("@IdAppointment", SqlDbType.Int).Value = idAppointment;

        await using var reader = await command.ExecuteReaderAsync();

        if (!await reader.ReadAsync())
            return null;

        return new AppointmentState(
            reader.GetString(reader.GetOrdinal("Status")),
            reader.GetDateTime(reader.GetOrdinal("AppointmentDate"))
        );
    }

    private sealed record AppointmentState(string Status, DateTime AppointmentDate);
}
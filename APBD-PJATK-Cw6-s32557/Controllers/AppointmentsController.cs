using ClinicAdoNetApi.DTOs;
using ClinicAdoNetApi.Exceptions;
using ClinicAdoNetApi.Services;
using Microsoft.AspNetCore.Mvc;

namespace ClinicAdoNetApi.Controllers;

[ApiController]
[Route("api/appointments")]
public class AppointmentsController : ControllerBase
{
    private readonly IAppointmentService _appointmentService;

    public AppointmentsController(IAppointmentService appointmentService)
    {
        _appointmentService = appointmentService;
    }

    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<AppointmentListDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IEnumerable<AppointmentListDto>>> GetAppointments(
        [FromQuery] string? status,
        [FromQuery] string? patientLastName)
    {
        var appointments = await _appointmentService.GetAppointmentsAsync(status, patientLastName);

        return Ok(appointments);
    }

    [HttpGet("{idAppointment:int}")]
    [ProducesResponseType(typeof(AppointmentDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponseDto), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AppointmentDetailsDto>> GetAppointmentById(int idAppointment)
    {
        var appointment = await _appointmentService.GetAppointmentByIdAsync(idAppointment);

        if (appointment is null)
            return NotFound(new ErrorResponseDto { Message = "Appointment not found." });

        return Ok(appointment);
    }

    [HttpPost]
    [ProducesResponseType(typeof(AppointmentDetailsDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ErrorResponseDto), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponseDto), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AppointmentDetailsDto>> CreateAppointment(
        [FromBody] CreateAppointmentRequestDto request)
    {
        try
        {
            var createdAppointment = await _appointmentService.CreateAppointmentAsync(request);

            return CreatedAtAction(
                nameof(GetAppointmentById),
                new { idAppointment = createdAppointment.IdAppointment },
                createdAppointment);
        }
        catch (ApiException ex)
        {
            return StatusCode(ex.StatusCode, new ErrorResponseDto { Message = ex.Message });
        }
    }

    [HttpPut("{idAppointment:int}")]
    [ProducesResponseType(typeof(AppointmentDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponseDto), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponseDto), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponseDto), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AppointmentDetailsDto>> UpdateAppointment(
        int idAppointment,
        [FromBody] UpdateAppointmentRequestDto request)
    {
        try
        {
            var updatedAppointment = await _appointmentService.UpdateAppointmentAsync(idAppointment, request);

            if (updatedAppointment is null)
                return NotFound(new ErrorResponseDto { Message = "Appointment not found." });

            return Ok(updatedAppointment);
        }
        catch (ApiException ex)
        {
            return StatusCode(ex.StatusCode, new ErrorResponseDto { Message = ex.Message });
        }
    }

    [HttpDelete("{idAppointment:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponseDto), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponseDto), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeleteAppointment(int idAppointment)
    {
        try
        {
            var deleted = await _appointmentService.DeleteAppointmentAsync(idAppointment);

            if (!deleted)
                return NotFound(new ErrorResponseDto { Message = "Appointment not found." });

            return NoContent();
        }
        catch (ApiException ex)
        {
            return StatusCode(ex.StatusCode, new ErrorResponseDto { Message = ex.Message });
        }
    }
}
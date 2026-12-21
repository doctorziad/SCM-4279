using CoreWCF;
using RentalService.Services;

namespace RentalService.Soap;

[ServiceBehavior(Namespace = SoapConstants.Namespace, InstanceContextMode = InstanceContextMode.PerCall, IncludeExceptionDetailInFaults = false)]
public sealed class RentalAvailabilitySoapService : IRentalAvailabilitySoapService
{
    private readonly CreditsGateway _creditsGateway;
    private readonly ILogger<RentalAvailabilitySoapService> _logger;

    public RentalAvailabilitySoapService(
        CreditsGateway creditsGateway,
        ILogger<RentalAvailabilitySoapService> logger)
    {
        _creditsGateway = creditsGateway;
        _logger = logger;
    }

    public async Task<ResourceAvailabilityDto> GetResourceAvailabilityAsync(string resourceId)
    {
        if (string.IsNullOrWhiteSpace(resourceId))
        {
            var emptyFault = new ResourceAvailabilityFaultDto
            {
                ErrorCode = "InvalidResourceId",
                ResourceId = resourceId,
                Message = "resourceId must be a non-empty string."
            };
            throw new FaultException<ResourceAvailabilityFaultDto>(
                emptyFault,
                new FaultReason(emptyFault.Message),
                new FaultCode("Client"));
        }

        var normalized = resourceId.Trim();
        var outcome = await _creditsGateway.GetAvailabilityAsync(normalized);

        if (!outcome.IsSuccess || outcome.Value is null)
        {
            var faultCode = outcome.HttpStatusCode is 400 or 404 ? "Client" : "Server";
            var faultDetail = new ResourceAvailabilityFaultDto
            {
                ErrorCode = outcome.ErrorCode,
                ResourceId = normalized,
                Message = outcome.Message
            };

            _logger.LogWarning("SOAP GetResourceAvailability fault for resource={ResourceId}: {Code} {Msg}",
                normalized, outcome.ErrorCode, outcome.Message);

            throw new FaultException<ResourceAvailabilityFaultDto>(
                faultDetail,
                new FaultReason(faultDetail.Message),
                new FaultCode(faultCode));
        }

        var value = outcome.Value;
        return new ResourceAvailabilityDto
        {
            ResourceId = value.ResourceId,
            TotalCapacity = value.TotalCapacity,
            ReservedCredits = value.ReservedCredits,
            RemainingCapacity = value.RemainingCapacity,
            Available = value.Available
        };
    }
}

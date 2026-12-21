using System.Runtime.Serialization;
using CoreWCF;

namespace RentalService.Soap;

public static class SoapConstants
{
    public const string Namespace = "http://scm-4279.local/soap/rental-availability";
}

[ServiceContract(Namespace = SoapConstants.Namespace, Name = "IRentalAvailabilitySoapService")]
public interface IRentalAvailabilitySoapService
{
    [OperationContract]
    [FaultContract(typeof(ResourceAvailabilityFaultDto), Name = "ResourceAvailabilityFault")]
    Task<ResourceAvailabilityDto> GetResourceAvailabilityAsync(string resourceId);
}

[DataContract(Namespace = SoapConstants.Namespace)]
public sealed class ResourceAvailabilityDto
{
    [DataMember(Order = 1)]
    public string ResourceId { get; set; } = string.Empty;

    [DataMember(Order = 2)]
    public int TotalCapacity { get; set; }

    [DataMember(Order = 3)]
    public int ReservedCredits { get; set; }

    [DataMember(Order = 4)]
    public int RemainingCapacity { get; set; }

    [DataMember(Order = 5)]
    public bool Available { get; set; }
}

[DataContract(Namespace = SoapConstants.Namespace)]
public sealed class ResourceAvailabilityFaultDto
{
    [DataMember(Order = 1)]
    public string ErrorCode { get; set; } = string.Empty;

    [DataMember(Order = 2)]
    public string? ResourceId { get; set; }

    [DataMember(Order = 3)]
    public string Message { get; set; } = string.Empty;
}

using AutoMapper;
using RenovoWorkshop.Api.DTOs;
using RenovoWorkshop.Domain.Entities;

namespace RenovoWorkshop.Api.Mapping;

public class AutoMapperProfile : Profile
{
    public AutoMapperProfile()
    {
        // Customer mappings
        CreateMap<Customer, CustomerDto>()
            .ForMember(dest => dest.VehicleCount, opt => opt.MapFrom(src => src.Vehicles.Count))
            .ForMember(dest => dest.ServiceOrderCount, opt => opt.MapFrom(src => src.ServiceOrders.Count));

        CreateMap<CreateCustomerDto, Customer>();
        CreateMap<UpdateCustomerDto, Customer>()
            .ForMember(dest => dest.City, opt => opt.Condition(src => src.City != null))
            .ForMember(dest => dest.State, opt => opt.Condition(src => src.State != null))
            .ForMember(dest => dest.ZipCode, opt => opt.Condition(src => src.ZipCode != null))
            .ForMember(dest => dest.StateRegistration, opt => opt.Condition(src => src.StateRegistration != null))
            .ForMember(dest => dest.CityRegistration, opt => opt.Condition(src => src.CityRegistration != null));

        // Vehicle mappings
        CreateMap<Vehicle, VehicleDto>()
            .ForMember(dest => dest.CustomerName, opt => opt.MapFrom(src => src.Customer.Name))
            .ForMember(dest => dest.ServiceOrderCount, opt => opt.MapFrom(src => src.ServiceOrders.Count));

        CreateMap<CreateVehicleDto, Vehicle>();
        CreateMap<UpdateVehicleDto, Vehicle>();

        // ServiceOrder mappings
        CreateMap<ServiceOrder, ServiceOrderDto>()
            .ForMember(dest => dest.AssignedUserName, opt => opt.MapFrom(src => src.AssignedUser != null ? src.AssignedUser.FullName : null))
            .ForMember(dest => dest.CustomerName, opt => opt.MapFrom(src => src.Customer.Name))
            .ForMember(dest => dest.VehiclePlate, opt => opt.MapFrom(src => src.Vehicle.Plate))
            .ForMember(dest => dest.VehicleBrand, opt => opt.MapFrom(src => src.Vehicle.Brand))
            .ForMember(dest => dest.VehicleModel, opt => opt.MapFrom(src => src.Vehicle.Model))
            .ForMember(dest => dest.VehicleColor, opt => opt.MapFrom(src => src.Vehicle.Color))
            .ForMember(dest => dest.VehicleYear, opt => opt.MapFrom(src => src.Vehicle.Year))
            .ForMember(dest => dest.VehicleMileage, opt => opt.MapFrom(src => src.Vehicle.Mileage))
            .ForMember(dest => dest.History, opt => opt.MapFrom(src => src.History))
            .ForMember(dest => dest.Items, opt => opt.MapFrom(src => src.Items));

        CreateMap<ServiceOrderHistory, ServiceOrderHistoryDto>();
        CreateMap<ServiceOrderPhoto, ServiceOrderPhotoDto>();
        CreateMap<CreateServiceOrderDto, ServiceOrder>();
        CreateMap<CreateServiceOrderWithCustomerVehicleDto, ServiceOrder>()
            .ForMember(dest => dest.CustomerId, opt => opt.Ignore())
            .ForMember(dest => dest.VehicleId, opt => opt.Ignore())
            .ForMember(dest => dest.Id, opt => opt.Ignore())
            .ForMember(dest => dest.Number, opt => opt.Ignore())
            .ForMember(dest => dest.EntryDate, opt => opt.Ignore());
        CreateMap<UpdateServiceOrderStatusDto, ServiceOrder>()
            .ForAllMembers(opts => opts.Condition((src, dest, srcMember) => srcMember != null));
        // ResponsibleUser/ProblemReported têm o mesmo nome na ServiceOrder e seriam
        // mapeados por convenção mesmo quando não enviados (virando null) — o controller
        // já aplica os dois manualmente só quando presentes, então ficam ignorados aqui.
        CreateMap<UpdateServiceOrderDto, ServiceOrder>()
            .ForMember(dest => dest.ResponsibleUser, opt => opt.Ignore())
            .ForMember(dest => dest.ProblemReported, opt => opt.Ignore())
            .ForMember(dest => dest.EstimatedDate, opt => opt.Ignore())
            .ForMember(dest => dest.CustomerId, opt => opt.Ignore());

        CreateMap<ServiceOrderItem, ServiceOrderItemDto>()
            .ForMember(dest => dest.ItemCode, opt => opt.MapFrom(src => src.InventoryItem != null ? src.InventoryItem.Code : string.Empty))
            .ForMember(dest => dest.ItemDescription, opt => opt.MapFrom(src => src.DisplayDescription))
            .ForMember(dest => dest.TotalValue, opt => opt.MapFrom(src => src.Quantity * src.UnitValue));

        // WorkshopSettings mappings
        CreateMap<WorkshopSettings, WorkshopSettingsDto>();
        CreateMap<UpdateWorkshopSettingsDto, WorkshopSettings>();

        // InventoryItem mappings
        CreateMap<InventoryItem, InventoryItemDto>();
        CreateMap<CreateInventoryItemDto, InventoryItem>();
        CreateMap<UpdateInventoryItemDto, InventoryItem>();

        // VehicleCheckList mappings
        CreateMap<VehicleCheckList, VehicleCheckListDto>()
            .ForMember(dest => dest.VehiclePlate, opt => opt.MapFrom(src => src.Vehicle.Plate))
            .ForMember(dest => dest.VehicleBrand, opt => opt.MapFrom(src => src.Vehicle.Brand))
            .ForMember(dest => dest.VehicleModel, opt => opt.MapFrom(src => src.Vehicle.Model));

        CreateMap<CreateCheckListDto, VehicleCheckList>();

        // TowServiceDetails mappings
        CreateMap<TowServiceDetails, TowServiceDetailsDto>();
        CreateMap<TowServiceDetailsDto, TowServiceDetails>();

        // Supplier mappings
        CreateMap<Supplier, SupplierDto>()
            .ForMember(dest => dest.PurchaseOrderCount, opt => opt.MapFrom(src => src.PurchaseOrders.Count));

        CreateMap<CreateSupplierDto, Supplier>();
        CreateMap<UpdateSupplierDto, Supplier>();

        // PurchaseOrder mappings
        CreateMap<PurchaseOrder, PurchaseOrderDto>()
            .ForMember(dest => dest.SupplierName, opt => opt.MapFrom(src => src.Supplier.Name))
            .ForMember(dest => dest.Items, opt => opt.MapFrom(src => src.Items));

        CreateMap<PurchaseOrderItem, PurchaseOrderItemDto>()
            .ForMember(dest => dest.ItemCode, opt => opt.MapFrom(src => src.InventoryItem.Code))
            .ForMember(dest => dest.ItemDescription, opt => opt.MapFrom(src => src.InventoryItem.Description))
            .ForMember(dest => dest.TotalValue, opt => opt.MapFrom(src => src.Quantity * src.UnitValue));

        CreateMap<CreatePurchaseOrderItemDto, PurchaseOrderItem>();
        CreateMap<CreatePurchaseOrderDto, PurchaseOrder>();

        // User mappings
        CreateMap<ApplicationUser, UserDto>();
        CreateMap<CreateUserDto, ApplicationUser>();
        CreateMap<UpdateUserDto, ApplicationUser>();
    }
}

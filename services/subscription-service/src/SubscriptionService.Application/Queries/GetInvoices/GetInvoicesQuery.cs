using MediatR;
using SubscriptionService.Application.DTOs;
using SubscriptionService.Application.Interfaces;

namespace SubscriptionService.Application.Queries.GetInvoices;

public record GetInvoicesQuery(
    Guid UserId,
    int Limit = 20,
    int Offset = 0
) : IRequest<List<InvoiceDto>>;

public class GetInvoicesHandler : IRequestHandler<GetInvoicesQuery, List<InvoiceDto>>
{
    private readonly IInvoiceRepository _invoiceRepository;

    public GetInvoicesHandler(IInvoiceRepository invoiceRepository)
    {
        _invoiceRepository = invoiceRepository;
    }

    public async Task<List<InvoiceDto>> Handle(GetInvoicesQuery request, CancellationToken cancellationToken)
    {
        return await _invoiceRepository.GetDtosByUserIdAsync(
            request.UserId,
            request.Limit,
            request.Offset,
            cancellationToken);
    }
}

using Blocks.Genesis;
using Identifier.DomainService.Dtos;
using Identifier.DomainService.People;

namespace Os.Worker.Consumers.Identifier
{
    public class CreateUserByEmailPostConsumer : IConsumer<CreateUserByEmailPostEvent>
    {
        private readonly IPeopleService _peopleService;

        public CreateUserByEmailPostConsumer(IPeopleService peopleService)
        {
            _peopleService = peopleService;
        }

        public async Task Consume(CreateUserByEmailPostEvent context)
        {
            await _peopleService.SendProjectInvitationToNewUser(context);
        }
    }
}

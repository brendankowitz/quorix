# Pipeline behaviors

Cross-cutting checks that wrap every handler as Medino `IPipelineBehavior<TRequest, TResponse>`
classes: schema and size validation, quotas per agent and per owner, trust-tier and sanction gates,
and the write-time safety rules from `Quorix.Safety`. A behavior short-circuits with an error result
before the handler runs; it never edits the request.

Register each behavior in `Infrastructure/ApplicationModule.cs` with
`builder.RegisterGeneric(typeof(SomeBehavior<,>)).As(typeof(IPipelineBehavior<,>))`.

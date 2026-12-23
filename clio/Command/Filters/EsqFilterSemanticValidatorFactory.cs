using System;
using Clio.Command.BusinessRules;
using Clio.Command.BusinessRules.Filters.Schema;

namespace Clio.Command.Filters;

internal interface IEsqFilterSemanticValidatorFactory {
	EsqFilterSemanticValidator Create(Guid packageUId);
}

internal sealed class EsqFilterSemanticValidatorFactory(IEntityBusinessRuleSchemaProvider entitySchemaProvider)
	: IEsqFilterSemanticValidatorFactory {

	public EsqFilterSemanticValidator Create(Guid packageUId) {
		FilterSchemaProvider schemaProvider = new(entitySchemaProvider);
		schemaProvider.Initialize(packageUId);
		return new EsqFilterSemanticValidator(schemaProvider);
	}
}

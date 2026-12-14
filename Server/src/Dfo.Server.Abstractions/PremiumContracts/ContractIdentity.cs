namespace Dfo.Server.Abstractions.PremiumContracts;

public readonly record struct ContractId(string Value);
public readonly record struct ContractActionId(string Value);
public readonly record struct ContractActionKey(ContractId Contract, ContractActionId Action);

---
description: a persisted business-rule expression has no "type" member when its type is Const, because the platform enum's Const is zero and the default is omitted on re-serialization
applies-to:
  - clio.mcp.e2e/Support/Creatio/BusinessRuleAddonReadback.cs
  - clio/Command/BusinessRules/BusinessRuleMetadataDtos.cs
  - clio/Command/BusinessRules/Converters/SimpleToFullBusinessRuleConverter.cs
ticket: ENG-106293
date: 2026-12-10
---

**What is true** — clio sends `"type": "Const"` on every constant expression it writes, and the
metadata that `AddonSchemaDesignerService.svc/GetSchema` gives back has no `type` member on those
expressions at all. The other members survive: `typeName`, `dataValueTypeName` and `value` all read
back as sent. A `SysValue` expression keeps its `type`.

**Why it is this way** — the platform does not store clio's JSON verbatim. It deserializes into
`Terrasoft.Core.BusinessRules.Models.Expressions.BusinessRuleExpression` and re-serializes, and
`BusinessRuleExpression.Type` is the enum `BusinessRuleExpressionType`, whose members are
`Const = 0`, `SysValue = 1`, `SysSetting = 2`, `AttributeValue = 3`, `AttributeProperty = 4`. The
default value is omitted, so the zero member disappears and every other one survives. Nothing about
`Const` is special except its number.

**What breaks if you ignore it** — a readback assertion written from the payload clio sends fails on
a live stand and nowhere else, which costs a stand to diagnose: that is how
`BusinessRuleCreate_Should_Create_Paired_Set_And_Clear_Lookup_Rules_In_Creatio` first went red on the
ATF lane, asserting `type == "Const"` on an expression the platform had already normalized. Do not
read the missing `type` as a dropped field either — clio must keep sending it, because the designer's
own payload carries it and nothing says the platform's reader treats it as optional on the way in.

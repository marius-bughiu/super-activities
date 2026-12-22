/**
 * @name Parameterless async method returns void
 * @description Callers cannot await completion or observe exceptions through a task.
 * @kind problem
 * @problem.severity warning
 * @precision high
 * @id super/csharp/async-void
 * @tags maintainability
 */

import csharp

from Method m
where
  m.fromSource() and m.isAsync() and m.getReturnType() instanceof VoidType and
  m.getNumberOfParameters() = 0
select m, "Return a Task so callers can await this method."

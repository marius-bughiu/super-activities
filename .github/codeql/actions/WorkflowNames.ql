/**
 * @name Missing or duplicate workflow name
 * @description Distinct workflow names make CI and release runs easier to identify.
 * @kind problem
 * @problem.severity warning
 * @precision high
 * @id super/actions/workflow-name
 * @tags maintainability
 */

import actions

from Workflow w
where
  not exists(w.getName()) or
  w.getName() = "" or
  exists(Workflow other | other != w and other.getName() = w.getName())
select w, "Give this workflow a unique name."

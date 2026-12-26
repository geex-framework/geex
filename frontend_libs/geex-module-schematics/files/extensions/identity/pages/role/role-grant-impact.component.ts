import { Component, inject, input } from "@angular/core";
import { GEEX_I18N } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import type { RoleGrantImpact } from "../../graphql/role.operations.gql";

@Component({
  selector: "app-role-grant-impact",
  standalone: true,
  imports: [SharedModule],
  templateUrl: "./role-grant-impact.component.html",
})
export class RoleGrantImpactComponent {
  readonly I18N = inject(GEEX_I18N);
  readonly impact = input.required<RoleGrantImpact>();
}

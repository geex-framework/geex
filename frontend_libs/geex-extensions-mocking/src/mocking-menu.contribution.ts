import { inject, Injectable } from "@angular/core";
import {
  geex,
  GEEX_SUPER_ADMIN_USER_ID,
  type GeexMenuContribution,
  type GeexMenuContributionContext,
  type GeexMenuItem,
} from "@geexcode/geex-angular";

@Injectable()
export class MockingMenuContribution implements GeexMenuContribution {
  private readonly superAdminId = inject(GEEX_SUPER_ADMIN_USER_ID);

  async resolve(user: GeexMenuContributionContext): Promise<GeexMenuItem[]> {
    const capabilities = await geex.mocking.getCapabilities();
    if (!capabilities.enabled || !capabilities.management || user.id !== this.superAdminId) {
      return [];
    }
    return [
      {
        text: "模拟服务",
        i18n: "Mocking.title",
        link: "/mocking",
        icon: "anticon-experiment",
        group: false,
        children: [],
        hide: false,
      },
    ];
  }
}

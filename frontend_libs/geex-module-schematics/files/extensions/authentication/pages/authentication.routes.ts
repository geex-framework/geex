import { Routes } from "@angular/router";

import { UserLoginComponent } from "./login.page";
import { UserRegisterComponent } from "./register.page";
import { UserLoginLinkPage } from "./user-login-link.page";

export const authenticationPagesRoutes: Routes = [
  { path: "login", component: UserLoginComponent },
  { path: "forgot-password", loadComponent: () => import("./forgot-password.page").then(m => m.ForgotPasswordPage) },
  { path: "user-login-link", component: UserLoginLinkPage },
  { path: "register", component: UserRegisterComponent },
];

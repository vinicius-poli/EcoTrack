import { Component, computed } from '@angular/core';
import { RouterLink } from '@angular/router';
import { NavbarComponent } from '../shared/navbar/navbar.component';

@Component({
  selector: 'app-home',
  imports: [RouterLink, NavbarComponent],
  templateUrl: './home.component.html',
})
export class HomeComponent {
  readonly isAdministrador = computed(() => {
    try {
      const perfil =
        localStorage.getItem('perfil') ??
        localStorage.getItem('role') ??
        localStorage.getItem('user_role') ??
        '';

      return perfil.trim().toLowerCase() === 'administrador';
    } catch {
      return false;
    }
  });
}
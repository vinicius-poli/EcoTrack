import { Component, OnInit, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { NavbarComponent } from '../shared/navbar/navbar.component';

@Component({
  selector: 'app-home',
  imports: [RouterLink, NavbarComponent],
  templateUrl: './home.component.html',
})
export class HomeComponent implements OnInit {
  private static readonly CHAVE_SESSAO = 'ecotrack_sessao_autenticada';

  readonly isAdministrador = signal(false);

  ngOnInit(): void {
    this.isAdministrador.set(this.verificarAdministrador());
  }

  private verificarAdministrador(): boolean {
    try {
      const bruto = localStorage.getItem(HomeComponent.CHAVE_SESSAO);
      if (!bruto) return false;

      const sessao = JSON.parse(bruto);
      const token = typeof sessao?.token === 'string' ? sessao.token : null;
      if (!token) return false;

      const partes = token.split('.');
      if (partes.length !== 3) return false;

      const base64 = partes[1].replace(/-/g, '+').replace(/_/g, '/');
      const jsonPayload = decodeURIComponent(
        atob(base64)
          .split('')
          .map((c) => '%' + ('00' + c.charCodeAt(0).toString(16)).slice(-2))
          .join('')
      );

      const payload = JSON.parse(jsonPayload);
      const role =
        payload['role'] ??
        payload['http://schemas.microsoft.com/ws/2008/06/identity/claims/role'] ??
        '';

      return typeof role === 'string' && role.trim().toLowerCase() === 'administrador';
    } catch {
      return false;
    }
  }
}
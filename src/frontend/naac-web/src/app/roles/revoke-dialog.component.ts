import { Component, inject } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MAT_DIALOG_DATA, MatDialogModule } from '@angular/material/dialog';

export interface RevokeConfirmation {
  roleName: string;
  personName: string;
  scope: string;
}

@Component({
  imports: [MatButtonModule, MatDialogModule],
  selector: 'app-revoke-dialog',
  template: `
    <h2 mat-dialog-title>Revocar asignación</h2>
    <mat-dialog-content>
      <p>
        {{ data.personName }} dejará de tener el rol «{{ data.roleName }}» en: {{ data.scope }}. El
        cambio se aplica de inmediato.
      </p>
    </mat-dialog-content>
    <mat-dialog-actions align="end">
      <button mat-button type="button" [mat-dialog-close]="false">Cancelar</button>
      <button mat-flat-button type="button" [mat-dialog-close]="true">Revocar</button>
    </mat-dialog-actions>
  `,
})
export class RevokeDialogComponent {
  readonly data = inject<RevokeConfirmation>(MAT_DIALOG_DATA);
}

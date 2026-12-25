<?php
declare(strict_types=1);

use Shuheng\Controllers\WalletController;

return [
    ['GET', '/wallet', [WalletController::class, 'summary']],
    ['GET', '/wallet/entries', [WalletController::class, 'entries']],
    ['GET', '/wallet/cards', [WalletController::class, 'cards']],
    ['POST', '/wallet/cards', [WalletController::class, 'issue']],
    ['POST', '/wallet/cards/{id}/void', [WalletController::class, 'voidCard']],
    ['POST', '/wallet/redeem', [WalletController::class, 'redeem']],
];

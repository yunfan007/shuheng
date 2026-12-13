<?php
declare(strict_types=1);

/**
 * 司法模块常驻数据。每次连接执行一次幂等检查：
 * 1. 建立“司法监察员”职务，供独立抗诉；
 * 2. 首次导入纲要第二十八章罪名目录，管理员后续可增补或停用，不覆盖已修改数据。
 */
function seed_judicial(PDO $pdo): void
{
    $pdo->exec("INSERT INTO roles (code, name, description, rank, is_administrative)
        SELECT 'JUDICIAL_INSPECTOR', '司法监察员',
               '独立监督司法工作之合法性与一致性，不得兼任中央工作委员会委员；行使抗诉与司法建议之权。',
               60, 0
        WHERE NOT EXISTS (SELECT 1 FROM roles WHERE code = 'JUDICIAL_INSPECTOR')");

    $count = (int) $pdo->query('SELECT COUNT(*) FROM offense_definitions')->fetchColumn();
    if ($count > 0) return;

    $file = __DIR__ . '/judicial_offenses.json';
    if (!is_file($file)) return;
    $rows = json_decode((string) file_get_contents($file), true);
    if (!is_array($rows)) return;

    $stmt = $pdo->prepare('INSERT INTO offense_definitions
        (code, name, article, min_sanction, max_sanction, fine_min, fine_max,
         suspension_min_days, suspension_max_days, allows_confiscation, allows_expulsion,
         allows_unwelcome_list, is_active, notes)
        VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 1, ?)');
    foreach ($rows as $row) {
        $stmt->execute([
            $row['code'], $row['name'], $row['article'], $row['min_sanction'], $row['max_sanction'],
            $row['fine_min'], $row['fine_max'], $row['suspension_min_days'], $row['suspension_max_days'],
            $row['allows_confiscation'], $row['allows_expulsion'], $row['allows_unwelcome_list'],
            '依纲要第二十八章整理；具体裁量应结合第二十七章从重、从轻、减轻规则。',
        ]);
    }
}

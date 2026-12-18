// Script to extract the DCS Liberation/Retribution weapons YAML files

const fs = require('fs');
const path = require('path');
const yaml = require('js-yaml');

// Directory containing YAML files
const weaponsDir = path.join(__dirname, 'weapons');

// Recursively read all YAML files in a directory tree
function readYamlFilesRecursively(dir) {
    let results = [];
    const list = fs.readdirSync(dir);

    list.forEach(file => {
        const filePath = path.join(dir, file);
        const stat = fs.statSync(filePath);

        if (stat && stat.isDirectory()) {
            results = results.concat(readYamlFilesRecursively(filePath));
        } else if (
            stat && stat.isFile() &&
            (file.endsWith('.yaml') || file.endsWith('.yml'))
        ) {
            try {
                const fileContents = fs.readFileSync(filePath, 'utf8');
                const data = yaml.load(fileContents);
                results.push({...data, WeaponType: path.basename(dir)});
            } catch (error) {
                console.error(`Error processing file ${filePath}:`, error);
            }
        }
    });

    return results;
}

// Load YAML data from all files in the weapons directory and subdirectories
const yamlDataArray = readYamlFilesRecursively(weaponsDir);

fs.writeFileSync(path.join(__dirname, 'WeaponsByDate.json'), JSON.stringify(yamlDataArray, null, 2));
console.log('Output saved to output.json');